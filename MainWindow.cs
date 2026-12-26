using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Windows.UI.ViewManagement;
using WinForms = System.Windows.Forms;

namespace Dicta;

public sealed class MainWindow : Window
{
    private static readonly bool IsDevMode = Environment.GetEnvironmentVariable("DICTA_DEV") == "1";
    private static readonly bool LiveInsertEnabled = Environment.GetEnvironmentVariable("DICTA_LIVE") == "1";
    private static readonly TimeSpan IdleUnloadDelay = TimeSpan.FromSeconds(30);

    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExTopmost = 0x00000008;

    private enum DictationPhase
    {
        Idle,
        LoadingModel,
        Listening,
        Transcribing,
        Typing,
        Notice
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref Margins margins);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

    private readonly EdgeGlowControl _overlay = new();
    private readonly AudioRecorder _recorder = new();
    private readonly WhisperService _whisper = new();
    private readonly PushToTalkHook _keyHook = new();
    private readonly SoundFeedback _sounds = new();
    private readonly AudioDucker _ducker = new();
    private readonly UISettings _uiSettings = new();
    private readonly SemaphoreSlim _insertLock = new(1, 1);

    private IntPtr _hwnd;
    private IntPtr _targetHwnd;

    private DictationPhase _phase = DictationPhase.Idle;
    private CancellationTokenSource? _modelCts;
    private CancellationTokenSource? _noticeCts;
    private CancellationTokenSource? _liveCts;
    private CancellationTokenSource? _idleUnloadCts;
    private Task? _modelLoadTask;
    private string _insertedText = "";

    public MainWindow()
    {
        Title = "Dicta";
        WindowStyle = WindowStyle.None;
        Background = System.Windows.Media.Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;

        Content = _overlay;
        _overlay.Hidden += () =>
        {
            if (_phase == DictationPhase.Idle)
                Hide();
        };

        _recorder.LevelsUpdated += OnAudioLevelsUpdated;

        _keyHook.HoldStarted += () => _ = Dispatcher.BeginInvoke(HandleHoldStart);
        _keyHook.HoldEnded += () => _ = Dispatcher.BeginInvoke(HandleHoldEnd);
        _keyHook.EscapePressed += () => _ = Dispatcher.BeginInvoke(CancelRecording);

        _uiSettings.ColorValuesChanged += OnWindowsColorsChanged;

        ApplyAccentTint();
        MoveToActiveMonitor();

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            AppLog.Write("Lifecycle", "Native 2D overlay ready (no WebView2)");
            Hide();
            if (!WhisperService.ModelExists(_whisper.CurrentPreset))
                StartBackgroundModelLoad();

            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(20));
                bool launched = await UpdateChecker.CheckAndApplyAsync(() => _phase == DictationPhase.Idle);
                if (launched) _ = Dispatcher.BeginInvoke(() => System.Windows.Application.Current.Shutdown());
            });
        };
        Closed += OnWindowClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd == IntPtr.Zero) return;

        ReapplyExStyles();

        var src = HwndSource.FromHwnd(_hwnd);
        if (src?.CompositionTarget is not null)
            src.CompositionTarget.BackgroundColor = System.Windows.Media.Colors.Transparent;
        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(_hwnd, ref margins);

        if (_keyHook.Install())
            AppLog.Write("Hotkey", "Installed Right Alt push-to-talk hook");
        else
            AppLog.Write("Warn", $"Failed to install Right Alt hook (win32 error={Marshal.GetLastWin32Error()}).");

        MoveToActiveMonitor();
    }

    private void StartBackgroundModelLoad()
    {
        if (_modelLoadTask is not null && !_modelLoadTask.IsCompleted) return;

        _modelCts?.Cancel();
        _modelCts = new CancellationTokenSource();
        var ct = _modelCts.Token;

        var spec = _whisper.CurrentSpec;
        var needsDownload = !WhisperService.ModelExists(_whisper.CurrentPreset);

        if (IsDevMode && needsDownload)
        {
            _phase = DictationPhase.LoadingModel;
            EnsureOverlayVisible();
            _overlay.SetModelProgress("downloading", 0, 0, Math.Round(spec.ApproxBytes / (1024.0 * 1024.0), 0));
        }

        var progress = new Progress<ModelProgress>(p =>
        {
            if (!IsDevMode) return;
            Dispatcher.Invoke(() =>
            {
                if (_phase == DictationPhase.Listening || _phase == DictationPhase.Transcribing)
                    return;

                _phase = DictationPhase.LoadingModel;
                EnsureOverlayVisible();
                _overlay.SetModelProgress(
                    p.Stage,
                    Math.Round(p.Percent, 1),
                    Math.Round(p.DownloadedBytes / (1024.0 * 1024.0), 0),
                    Math.Round(p.TotalBytes / (1024.0 * 1024.0), 0));
            });
        });

        _modelLoadTask = Task.Run(async () =>
        {
            try
            {
                await _whisper.EnsureReadyAsync(progress, ct);
                Dispatcher.Invoke(() =>
                {
                    if (IsDevMode && _phase == DictationPhase.LoadingModel)
                    {
                        ShowTransientNotice("ready", $"Готово · {spec.DisplayName} · Right Alt", 1500);
                    }
                    else if (_phase == DictationPhase.LoadingModel)
                    {
                        _phase = DictationPhase.Idle;
                        _overlay.SetPhase("idle");
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLog.Write("Error", $"Whisper model init failed: {ex.Message}");
                Dispatcher.Invoke(() =>
                {
                    _ducker.PulseDuck(_sounds.PlayError);
                    ShowTransientNotice("error", "Не удалось загрузить модель", 2400);
                });
            }
        }, ct);
    }

    private void HandleHoldStart()
    {
        if (_phase == DictationPhase.Listening || _phase == DictationPhase.Transcribing) return;

        if (!InputFieldDetector.TryGetFocusedTextInput(out _targetHwnd, out var reason))
        {
            AppLog.Write("Input", $"Blocked — no editable input focused ({reason})");
            _ducker.PulseDuck(_sounds.PlayError);
            ShowTransientNotice("no_input", "Нет поля ввода", 1100);
            return;
        }
        AppLog.Write("Input", $"Editable field detected ({reason}, hwnd=0x{_targetHwnd:X})");

        if (!_whisper.IsReady)
        {
            StartBackgroundModelLoad();
        }

        BeginRecording();
    }

    private void HandleHoldEnd()
    {
        if (_phase != DictationPhase.Listening) return;
        _ = StopAndTranscribeAsync();
    }

    private void BeginRecording()
    {
        _noticeCts?.Cancel();
        _idleUnloadCts?.Cancel();
        _liveCts?.Cancel();
        _insertedText = "";

        try
        {
            _recorder.Start();
        }
        catch (Exception ex)
        {
            AppLog.Write("Error", $"Microphone start failed: {ex.Message}");
            _ducker.PulseDuck(_sounds.PlayError);
            ShowTransientNotice("error", "Микрофон недоступен", 1800);
            return;
        }

        _phase = DictationPhase.Listening;
        _keyHook.InterceptEscape = true;
        _ducker.Duck();
        _sounds.PlayStart();
        EnsureOverlayVisible();
        _overlay.SetPhase("listening");
        AppLog.Write("Hotkey", $"Recording started (Right Alt held, live={LiveInsertEnabled})");

        if (LiveInsertEnabled)
        {
            _liveCts = new CancellationTokenSource();
            _ = RunLiveInsertLoopAsync(_liveCts.Token);
        }
    }

    private void CancelRecording()
    {
        if (_phase != DictationPhase.Listening) return;
        _keyHook.InterceptEscape = false;
        _liveCts?.Cancel();
        _recorder.Stop();
        _ducker.Restore();
        _sounds.PlayStop();
        var toDelete = _insertedText.Length;
        _insertedText = "";
        AppLog.Write("Hotkey", "Recording cancelled (Esc)");

        if (toDelete > 0)
        {
            _ = Task.Run(async () =>
            {
                await _insertLock.WaitAsync();
                try
                {
                    await Dispatcher.InvokeAsync(() => TextInserter.DeleteCharsAsync(toDelete, _targetHwnd)).Task.Unwrap();
                }
                finally { _insertLock.Release(); }
            });
        }

        ShowTransientNotice("cancelled", "Отменено", 550);
        ScheduleIdleUnload();
    }

    private async Task RunLiveInsertLoopAsync(CancellationToken ct)
    {
        int lastSampleCount = 0;
        const int minStartSamples = (int)(AudioRecorder.SampleRate * 0.85);
        const int minDeltaSamples = (int)(AudioRecorder.SampleRate * 0.50);

        try
        {
            await Task.Delay(750, ct);

            while (!ct.IsCancellationRequested && _phase == DictationPhase.Listening)
            {
                var (raw, peakRms, count) = _recorder.GetSnapshot();

                if (count >= minStartSamples &&
                    count - lastSampleCount >= minDeltaSamples &&
                    peakRms >= 0.0012f)
                {
                    lastSampleCount = count;
                    var (prepared, _, _, hasLiveSpeech, _) = AudioRecorder.PrepareForWhisper(raw);
                    if (!hasLiveSpeech)
                    {
                        await Task.Delay(320, ct);
                        continue;
                    }
                    var result = await _whisper.TranscribeAsync(prepared, ct);

                    if (ct.IsCancellationRequested || _phase != DictationPhase.Listening)
                        break;

                    var interim = (result.Text ?? string.Empty).Trim().TrimEnd('.', ',', '…');
                    if (string.IsNullOrEmpty(interim))
                    {
                        await Task.Delay(320, ct);
                        continue;
                    }

                    if (_targetHwnd != IntPtr.Zero && GetForegroundWindow() != _targetHwnd)
                        break;

                    await ApplyLiveDiffAsync(interim, isFinal: false, ct);
                }

                await Task.Delay(320, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Write("Warn", $"Live insert step skipped: {ex.Message}");
        }
    }

    private async Task ApplyLiveDiffAsync(string nextText, bool isFinal, CancellationToken ct = default)
    {
        await _insertLock.WaitAsync(ct);
        try
        {
            var prev = _insertedText;
            if (string.Equals(prev, nextText, StringComparison.Ordinal))
                return;

            int prefix = CommonPrefixLength(prev, nextText);
            int deleteCount = prev.Length - prefix;

            if (!isFinal && deleteCount > 16 && prev.Length > 20)
                return;

            var append = nextText[prefix..];
            await Dispatcher.InvokeAsync(() =>
                TextInserter.ReplaceSuffixAsync(deleteCount, append, _targetHwnd)).Task.Unwrap();

            _insertedText = nextText;
        }
        finally
        {
            _insertLock.Release();
        }
    }

    private static int CommonPrefixLength(string a, string b)
    {
        int n = Math.Min(a.Length, b.Length);
        int i = 0;
        while (i < n && a[i] == b[i]) i++;
        return i;
    }

    private async Task StopAndTranscribeAsync()
    {
        _keyHook.InterceptEscape = false;
        _liveCts?.Cancel();

        var (rawSamples, peakRms, duration) = _recorder.Stop();
        _ducker.Restore();
        _sounds.PlayStop();

        var (samples, gain, origPeak, hasSpeech, speechMs) = AudioRecorder.PrepareForWhisper(rawSamples);
        if (duration.TotalSeconds < 0.20 || !hasSpeech)
        {
            AppLog.Write("Whisper", $"Skipped silence/noise (dur={duration.TotalSeconds:0.00}s, peak={origPeak:0.0000}, speech={speechMs:0}ms, rmsPeak={peakRms:0.0000})");
            ShowTransientNotice("empty", "Тишина", 550);
            ScheduleIdleUnload();
            return;
        }

        var trimmedSec = samples.Length / (double)AudioRecorder.SampleRate;

        _phase = DictationPhase.Transcribing;
        EnsureOverlayVisible();
        _overlay.SetPhase("transcribing");
        AppLog.Write("Whisper", $"Final pass {trimmedSec:0.00}s (raw={duration.TotalSeconds:0.00}s, speech={speechMs:0}ms, peak={origPeak:0.0000}, gain={gain:0.0}x)");

        try
        {
            var sw = Stopwatch.StartNew();
            var result = await _whisper.TranscribeAsync(samples);
            sw.Stop();

            if (string.IsNullOrWhiteSpace(result.Text))
            {
                if (_insertedText.Length > 0)
                {
                    await TextInserter.DeleteCharsAsync(_insertedText.Length, _targetHwnd);
                    _insertedText = "";
                }
                AppLog.Write("Whisper", $"No speech detected ({sw.ElapsedMilliseconds}ms)");
                ShowTransientNotice("empty", "Не расслышал", 850);
                ScheduleIdleUnload();
                return;
            }

            var langBadge = string.IsNullOrEmpty(result.Language)
                ? ""
                : result.Language.ToUpperInvariant();

            AppLog.Write("Whisper", $"[{langBadge}] ({sw.ElapsedMilliseconds}ms, {result.Text.Length} chars)");

            _phase = DictationPhase.Typing;
            _noticeCts?.Cancel();
            _noticeCts = new CancellationTokenSource();
            var ct = _noticeCts.Token;

            if (_insertedText.Length > 0)
                await ApplyLiveDiffAsync(result.Text, isFinal: true);
            else
                await TextInserter.InsertAsync(result.Text, _targetHwnd);

            _insertedText = "";
            _overlay.SetPhase("done", language: langBadge);

            await Task.Delay(240, ct);

            if (!ct.IsCancellationRequested && _phase == DictationPhase.Typing)
            {
                _phase = DictationPhase.Idle;
                _overlay.SetPhase("idle");
                ScheduleIdleUnload();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Write("Error", $"Transcription failed: {ex.Message}");
            _ducker.PulseDuck(_sounds.PlayError);
            ShowTransientNotice("error", "Ошибка распознавания", 2000);
            ScheduleIdleUnload();
        }
    }

    private void ScheduleIdleUnload()
    {
        _idleUnloadCts?.Cancel();
        _idleUnloadCts = new CancellationTokenSource();
        var ct = _idleUnloadCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(IdleUnloadDelay, ct);
                if (ct.IsCancellationRequested || _phase != DictationPhase.Idle)
                    return;

                await _whisper.UnloadAsync();
                TrimWorkingSet();
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    private static void TrimWorkingSet()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            SetProcessWorkingSetSize(proc.Handle, (IntPtr)(-1), (IntPtr)(-1));
        }
        catch { }
    }

    private void ShowTransientNotice(string kind, string message, int durationMs)
    {
        _noticeCts?.Cancel();
        _noticeCts = new CancellationTokenSource();
        var ct = _noticeCts.Token;

        _phase = kind == "loading_wait" ? DictationPhase.LoadingModel : DictationPhase.Notice;
        EnsureOverlayVisible();
        _overlay.SetPhase(kind, message: message);

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(durationMs, ct);
                Dispatcher.Invoke(() =>
                {
                    if (!ct.IsCancellationRequested && _phase == DictationPhase.Notice)
                    {
                        _phase = DictationPhase.Idle;
                        _overlay.SetPhase("idle");
                    }
                });
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    private void OnAudioLevelsUpdated(float level, float[] bands)
    {
        if (_phase != DictationPhase.Listening) return;
        var elapsed = _recorder.Elapsed.TotalSeconds;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_phase != DictationPhase.Listening) return;
            _overlay.SetAudioLevels(level, bands, elapsed);
        });
    }

    private void EnsureOverlayVisible()
    {
        MoveToActiveMonitor();
        if (!IsVisible)
        {
            Show();
            ReapplyExStyles();
        }
    }

    private void ReapplyExStyles()
    {
        if (_hwnd == IntPtr.Zero) return;
        var exStyle = GetWindowLong(_hwnd, GwlExStyle);
        SetWindowLong(_hwnd, GwlExStyle, exStyle | WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopmost);
    }

    private void OnWindowsColorsChanged(UISettings sender, object args)
    {
        _ = Dispatcher.BeginInvoke(ApplyAccentTint);
    }

    private void ApplyAccentTint()
    {
        var t = ReadWindowsAccentTint();
        _overlay.SetAccentTint(t[0], t[1], t[2]);
    }

    private static double[] ReadWindowsAccentTint()
    {
        try
        {
            var ui = new UISettings();
            var c = ui.GetColorValue(UIColorType.Accent);
            double r = c.R / 255.0;
            double g = c.G / 255.0;
            double b = c.B / 255.0;

            double lum = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            if (lum < 0.42)
            {
                double lift = Math.Min(0.52, (0.50 - lum) * 0.9);
                r += (1.0 - r) * lift;
                g += (1.0 - g) * lift;
                b += (1.0 - b) * lift;
            }
            return [r, g, b];
        }
        catch (Exception ex)
        {
            AppLog.Write("Warn", $"Could not read Windows accent color: {ex.Message}");
            return [0.96, 0.97, 1.0];
        }
    }

    private void MoveToActiveMonitor()
    {
        var bounds = WinForms.Screen.FromPoint(WinForms.Cursor.Position).Bounds;

        var source = PresentationSource.FromVisual(this);
        double scaleX = 1.0, scaleY = 1.0;
        if (source?.CompositionTarget is not null)
        {
            scaleX = source.CompositionTarget.TransformFromDevice.M11;
            scaleY = source.CompositionTarget.TransformFromDevice.M22;
        }

        double fullW = bounds.Width * scaleX;
        double fullH = bounds.Height * scaleY;
        double stripH = Math.Max(180, (bounds.Height - 1) * scaleY * EdgeGlowControl.OverlayHeightFraction);

        Left = bounds.Left * scaleX;
        Top = bounds.Top * scaleY + fullH - stripH - 1 * scaleY;
        Width = fullW;
        Height = stripH;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _uiSettings.ColorValuesChanged -= OnWindowsColorsChanged;
        _modelCts?.Cancel();
        _noticeCts?.Cancel();
        _liveCts?.Cancel();
        _idleUnloadCts?.Cancel();
        _keyHook.Dispose();
        _recorder.Dispose();
        _ducker.Dispose();
        _whisper.Dispose();
        _sounds.Dispose();
    }
}
