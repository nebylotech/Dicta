using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Dicta;

internal sealed class EdgeGlowControl : Grid
{
    private const float CfgSpeed = 1.7f;

    public const double OverlayHeightFraction = 0.42;

    private readonly EdgeGlowEffect _glowEffect = new();
    private readonly System.Windows.Shapes.Rectangle _glowRect;

    private readonly Border _pill;
    private readonly StackPanel _pillContent;
    private readonly Ellipse _pillDot;
    private readonly StackPanel _waveBars;
    private readonly System.Windows.Shapes.Rectangle[] _bars = new System.Windows.Shapes.Rectangle[3];
    private readonly TextBlock _pillText;
    private readonly Border _langBadge;
    private readonly TextBlock _langText;
    private readonly System.Windows.Shapes.Path _checkIcon;
    private readonly System.Windows.Controls.ProgressBar _progressBar;
    private readonly TranslateTransform _pillTranslate = new(0, 14);
    private readonly TranslateTransform _shakeTranslate = new(0, 0);

    private bool _running;
    private long _lastTickMs;
    private float _time;
    private float _presence;
    private float _phaseMix;
    private float _warnMix;
    private float _level = 0.12f;
    private float _targetLevel = 0.12f;
    private readonly float[] _bands = new float[6];
    private readonly float[] _targetBands = new float[6];
    private float _tintR = 0.96f, _tintG = 0.97f, _tintB = 1.0f;
    private SolidColorBrush _accentBrush = new(Color.FromRgb(245, 247, 255));

    private string _phase = "idle";
    private bool _active;
    private bool _notifiedHidden;
    private double _elapsedSec;
    private float _shakeTime = -1f;

    public event Action? Hidden;

    public EdgeGlowControl()
    {
        ClipToBounds = false;
        IsHitTestVisible = false;

        _glowRect = new System.Windows.Shapes.Rectangle
        {
            Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            Effect = _glowEffect,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        Children.Add(_glowRect);

        _pillDot = new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = _accentBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };

        _waveBars = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0),
            Visibility = Visibility.Collapsed
        };
        for (int i = 0; i < 3; i++)
        {
            _bars[i] = new System.Windows.Shapes.Rectangle
            {
                Width = 3,
                Height = 12,
                RadiusX = 1.5,
                RadiusY = 1.5,
                Fill = _accentBrush,
                Margin = new Thickness(i == 0 ? 0 : 3, 0, 0, 0),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(1, 0.4)
            };
            _waveBars.Children.Add(_bars[i]);
        }

        _checkIcon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 1,6 L 4.5,9.5 L 11,1.5"),
            Stroke = _accentBrush,
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Width = 12,
            Height = 11,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0),
            Visibility = Visibility.Collapsed
        };

        _pillText = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromArgb(240, 255, 255, 255)),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        };

        _langText = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold
        };
        _langBadge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            Margin = new Thickness(0, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _langText,
            Visibility = Visibility.Collapsed
        };

        _pillContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _pillContent.Children.Add(_pillDot);
        _pillContent.Children.Add(_waveBars);
        _pillContent.Children.Add(_checkIcon);
        _pillContent.Children.Add(_pillText);
        _pillContent.Children.Add(_langBadge);

        _progressBar = new System.Windows.Controls.ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 3,
            Width = 220,
            Margin = new Thickness(0, 7, 0, 0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Color.FromArgb(32, 255, 255, 255)),
            Foreground = _accentBrush,
            Visibility = Visibility.Collapsed
        };

        var outerStack = new StackPanel { Orientation = Orientation.Vertical };
        outerStack.Children.Add(_pillContent);
        outerStack.Children.Add(_progressBar);

        var pillTransformGroup = new TransformGroup();
        pillTransformGroup.Children.Add(_pillTranslate);
        pillTransformGroup.Children.Add(_shakeTranslate);

        _pill = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(236, 12, 12, 16)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 8, 14, 8),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 44),
            Opacity = 0,
            RenderTransform = pillTransformGroup,
            Child = outerStack
        };
        Children.Add(_pill);

    }

    public void SetAccentTint(double r, double g, double b)
    {
        _tintR = (float)Math.Clamp(r, 0, 1);
        _tintG = (float)Math.Clamp(g, 0, 1);
        _tintB = (float)Math.Clamp(b, 0, 1);

        var color = Color.FromRgb((byte)(_tintR * 255), (byte)(_tintG * 255), (byte)(_tintB * 255));
        _accentBrush = new SolidColorBrush(color);
        _pillDot.Fill = _accentBrush;
        _checkIcon.Stroke = _accentBrush;
        _progressBar.Foreground = _accentBrush;
        foreach (var bar in _bars) bar.Fill = _accentBrush;
    }

    public void SetAudioLevels(float level, float[] bands, double elapsedSec)
    {
        _targetLevel = Math.Clamp(level, 0f, 1f);
        _elapsedSec = elapsedSec;
        for (int i = 0; i < 6; i++)
        {
            int idx = i * 2;
            float a = idx < bands.Length ? bands[idx] : 0f;
            float b = idx + 1 < bands.Length ? bands[idx + 1] : a;
            _targetBands[i] = Math.Clamp((a + b) * 0.5f, 0f, 1f);
        }
        if (_phase == "listening")
        {
            int s = (int)Math.Max(0, Math.Floor(elapsedSec));
            _pillText.Text = $"{s / 60}:{s % 60:00}";
        }
    }

    public void SetPhase(string phase, string? message = null, string? language = null)
    {
        _phase = phase;
        _progressBar.Visibility = Visibility.Collapsed;
        _pillDot.Visibility = Visibility.Collapsed;
        _waveBars.Visibility = Visibility.Collapsed;
        _checkIcon.Visibility = Visibility.Collapsed;
        _langBadge.Visibility = Visibility.Collapsed;
        _pillText.Margin = new Thickness(0);
        _pill.BorderBrush = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));

        if (phase == "idle")
        {
            _active = false;
            EnsureRunning();
            return;
        }

        _active = true;
        _notifiedHidden = false;

        switch (phase)
        {
            case "listening":
                _elapsedSec = 0;
                _pillDot.Visibility = Visibility.Visible;
                _pillText.Text = "0:00";
                break;

            case "transcribing":
                _waveBars.Visibility = Visibility.Visible;
                _pillText.Text = "Распознаю…";
                break;

            case "done":
                _checkIcon.Visibility = Visibility.Visible;
                _pillText.Text = "";
                if (!string.IsNullOrEmpty(language))
                {
                    _langText.Text = language;
                    _langBadge.Visibility = Visibility.Visible;
                }
                else
                {
                    _pillText.Text = "Готово";
                }
                break;

            case "no_input":
            case "error":
                _pillDot.Visibility = Visibility.Visible;
                _pillDot.Fill = new SolidColorBrush(Color.FromRgb(255, 142, 126));
                _pill.BorderBrush = new SolidColorBrush(Color.FromArgb(110, 255, 132, 118));
                _pillText.Text = message ?? (phase == "no_input" ? "Нет поля ввода" : "Ошибка");
                _shakeTime = 0f;
                break;

            default:
                _checkIcon.Visibility = Visibility.Visible;
                _pillText.Text = message ?? "";
                break;
        }

        if (phase != "no_input" && phase != "error")
            _pillDot.Fill = _accentBrush;

        EnsureRunning();
    }

    public void SetModelProgress(string stage, double percent, double downloadedMb, double totalMb)
    {
        _phase = "loading";
        _active = true;
        _notifiedHidden = false;

        _pillDot.Visibility = Visibility.Collapsed;
        _waveBars.Visibility = Visibility.Collapsed;
        _checkIcon.Visibility = Visibility.Collapsed;
        _langBadge.Visibility = Visibility.Collapsed;
        _progressBar.Visibility = Visibility.Visible;
        _progressBar.Value = Math.Clamp(percent, 2, 100);
        _pillText.Text = stage == "loading"
            ? "Загружаю модель…"
            : $"Скачиваю модель · {downloadedMb:0}/{totalMb:0} МБ";

        EnsureRunning();
    }

    private void EnsureRunning()
    {
        _glowRect.Visibility = Visibility.Visible;
        if (!_running)
        {
            _lastTickMs = Environment.TickCount64;
            _running = true;
            CompositionTarget.Rendering += OnFrame;
        }
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        long nowMs = Environment.TickCount64;
        float dt = Math.Clamp((nowMs - _lastTickMs) / 1000f, 0.001f, 0.05f);
        _lastTickMs = nowMs;

        _time += dt * CfgSpeed;

        float targetPresence = _active ? 1f : 0f;
        float rate = _active ? 11.0f : 11.5f;
        _presence += (targetPresence - _presence) * MathF.Min(1f, dt * rate);

        float targetShimmer = _phase == "transcribing" ? 1f : 0f;
        float targetWarn = (_phase == "no_input" || _phase == "error") ? 1f : 0f;
        _phaseMix += (targetShimmer - _phaseMix) * MathF.Min(1f, dt * 6f);
        _warnMix += (targetWarn - _warnMix) * MathF.Min(1f, dt * 8f);

        if (_phase == "transcribing")
        {
            _targetLevel = 0.36f + 0.14f * MathF.Sin(_time * 2.4f);
            for (int i = 0; i < 6; i++)
                _targetBands[i] = 0.25f + 0.35f * (0.5f + 0.5f * MathF.Sin(_time * 3.8f - i * 0.7f));

            for (int i = 0; i < 3; i++)
            {
                float wave = 0.5f + 0.5f * MathF.Sin(_time * 4.4f - i * 0.95f);
                var st = (ScaleTransform)_bars[i].RenderTransform;
                st.ScaleY = 0.32 + 0.68 * wave;
                _bars[i].Opacity = 0.45 + 0.55 * wave;
            }
        }
        else if (_phase == "listening")
        {
            float pulse = 0.65f + 0.35f * MathF.Sin(_time * 2.9f);
            _pillDot.Opacity = pulse;
        }
        else if (_phase != "listening")
        {
            _targetLevel = 0.16f;
            for (int i = 0; i < 6; i++) _targetBands[i] = 0.10f;
            _pillDot.Opacity = 1f;
        }

        float attack = 1f - MathF.Exp(-dt * 18f);
        float decay = 1f - MathF.Exp(-dt * 5.2f);
        _level += (_targetLevel - _level) * (_targetLevel > _level ? attack : decay);
        for (int i = 0; i < 6; i++)
            _bands[i] += (_targetBands[i] - _bands[i]) * (_targetBands[i] > _bands[i] ? attack : decay);

        _pill.Opacity = Math.Clamp(_presence * 1.15f, 0f, 1f);
        _pillTranslate.Y = (1f - _presence) * 14.0;
        if (_shakeTime >= 0f)
        {
            _shakeTime += dt;
            if (_shakeTime > 0.34f)
            {
                _shakeTime = -1f;
                _shakeTranslate.X = 0;
            }
            else
            {
                _shakeTranslate.X = MathF.Sin(_shakeTime * 52f) * 6.5f * (1f - _shakeTime / 0.34f);
            }
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        _glowEffect.Update(
            _time, _presence, _level, _phaseMix, _warnMix,
            _bands, _tintR, _tintG, _tintB,
            ActualWidth, ActualHeight, dpi.DpiScaleX, dpi.DpiScaleY);

        if (!_active && _presence < 0.01f)
        {
            _presence = 0f;
            _glowRect.Visibility = Visibility.Collapsed;
            _pill.Opacity = 0;
            _running = false;
            CompositionTarget.Rendering -= OnFrame;

            if (!_notifiedHidden)
            {
                _notifiedHidden = true;
                Hidden?.Invoke();
            }
        }
    }
}
