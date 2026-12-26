using System.IO;
using System.Text;
using Whisper.net;
using Whisper.net.Ggml;
using Whisper.net.LibraryLoader;

namespace Dicta;

internal enum WhisperModelPreset
{
    FastSmall,
    AccurateTurbo
}

internal sealed record ModelSpec(
    WhisperModelPreset Preset,
    string FileName,
    string DisplayName,
    GgmlType Type,
    QuantizationType Quantization,
    long ApproxBytes);

internal sealed record ModelProgress(string Stage, string ModelName, double Percent, long DownloadedBytes, long TotalBytes);
internal sealed record TranscriptionResult(string Text, string Language);

internal sealed class WhisperService : IDisposable
{
    public static readonly ModelSpec FastSmallSpec = new(
        WhisperModelPreset.FastSmall,
        "ggml-small-q5_1.bin",
        "small-q5_1",
        GgmlType.Small,
        QuantizationType.Q5_1,
        190_000_000);

    public static readonly ModelSpec AccurateTurboSpec = new(
        WhisperModelPreset.AccurateTurbo,
        "ggml-large-v3-turbo-q5_0.bin",
        "large-v3-turbo-q5_0",
        GgmlType.LargeV3Turbo,
        QuantizationType.Q5_0,
        574_000_000);

    private static readonly string[] SilenceArtifacts =
    [
        "[BLANK_AUDIO]",
        "[MUSIC]",
        "(music)",
        "[музыка]",
        "(музыка)",
        "[аплодисменты]",
        "(аплодисменты)",
        "[смех]",
        "(смех)",
        "Субтитры сделал DimaTorzok",
        "Продолжение следует...",
        "Thank you for watching.",
        "Thanks for watching.",
        "Thank you.",
        "Thanks.",
        "You",
        "Bye.",
        "Bye!",
        "Goodbye.",
        "Subtitles by the Amara.org community",
        "MBC 뉴스 이덕영입니다",
        "視聴ありがとうございました"
    ];

    private static readonly HashSet<string> ShortNoiseTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "you", "oh", "uh", "um", "hm", "hmm", "ah", "eh", "shh", "okay", "ok", "yes", "yeah", "no", "bye", "thanks", "thank you", "music", "applause", "laughter"
    };

    public static string ModelsDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Dicta",
        "models");

    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private readonly SemaphoreSlim _transcribeLock = new(1, 1);
    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;
    private bool _warmedOnce;

    public WhisperModelPreset CurrentPreset { get; private set; } = WhisperModelPreset.AccurateTurbo;
    public ModelSpec CurrentSpec => GetSpec(CurrentPreset);
    public string CurrentModelPath => Path.Combine(ModelsDirectory, CurrentSpec.FileName);
    public bool IsReady => _processor is not null;
    public string? ActiveRuntime { get; private set; }

    public static ModelSpec GetSpec(WhisperModelPreset preset) =>
        preset == WhisperModelPreset.AccurateTurbo ? AccurateTurboSpec : FastSmallSpec;

    public static bool ModelExists(WhisperModelPreset preset)
    {
        var path = Path.Combine(ModelsDirectory, GetSpec(preset).FileName);
        return File.Exists(path) && new FileInfo(path).Length > 40_000_000;
    }

    public async Task SwitchPresetAsync(WhisperModelPreset preset, IProgress<ModelProgress>? progress = null, CancellationToken ct = default)
    {
        if (CurrentPreset == preset && _processor is not null)
            return;

        await _loadLock.WaitAsync(ct);
        try
        {
            UnloadInternal();
            CurrentPreset = preset;
        }
        finally
        {
            _loadLock.Release();
        }

        await EnsureReadyAsync(progress, ct);
    }

    public async Task EnsureReadyAsync(IProgress<ModelProgress>? progress = null, CancellationToken ct = default)
    {
        if (_processor is not null) return;

        await _loadLock.WaitAsync(ct);
        try
        {
            if (_processor is not null) return;

            var spec = CurrentSpec;
            var modelPath = Path.Combine(ModelsDirectory, spec.FileName);
            Directory.CreateDirectory(ModelsDirectory);

            if (!File.Exists(modelPath) || new FileInfo(modelPath).Length < 40_000_000)
            {
                AppLog.Write("Whisper", $"Downloading model {spec.FileName} ({spec.DisplayName})...");
                await DownloadModelAsync(spec, modelPath, progress, ct);
            }

            progress?.Report(new ModelProgress("loading", spec.DisplayName, 100, spec.ApproxBytes, spec.ApproxBytes));
            AppLog.Write("Whisper", $"Loading {spec.FileName} (Vulkan -> CPU fallback)...");

            await Task.Run(async () =>
            {
                RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu];
                var factory = WhisperFactory.FromPath(modelPath);
                ActiveRuntime = RuntimeOptions.LoadedLibrary?.ToString() ?? "Unknown";

                var processor = factory.CreateBuilder()
                    .WithLanguage("auto")
                    .WithNoContext()
                    .WithTemperature(0f)
                    .WithTemperatureInc(0f)
                    .WithNoSpeechThreshold(0.55f)
                    .WithLogProbThreshold(-0.85f)
                    .WithGreedySamplingStrategy(g => g.WithBestOf(1))
                    .WithThreads(Math.Clamp(Environment.ProcessorCount - 2, 2, 6))
                    .Build();

                if (!_warmedOnce)
                {
                    var warmup = new float[AudioRecorder.SampleRate / 2];
                    await foreach (var _ in processor.ProcessAsync(warmup, ct)) { }
                    _warmedOnce = true;
                }

                _factory = factory;
                _processor = processor;
                GC.Collect(1, GCCollectionMode.Optimized, blocking: false);
            }, ct);

            AppLog.Write("Whisper", $"Model ready ({spec.DisplayName}, runtime={ActiveRuntime}, language=auto)");
        }
        finally
        {
            _loadLock.Release();
        }
    }

    private static async Task DownloadModelAsync(ModelSpec spec, string modelPath, IProgress<ModelProgress>? progress, CancellationToken ct)
    {
        var partPath = modelPath + ".part";
        try
        {
            if (File.Exists(partPath)) File.Delete(partPath);

            await using var stream = await WhisperGgmlDownloader.Default.GetGgmlModelAsync(
                spec.Type,
                spec.Quantization,
                ct);

            long total = spec.ApproxBytes;
            if (stream.CanSeek)
            {
                try { total = Math.Max(stream.Length, 1); } catch { }
            }

            await using var file = File.Create(partPath);
            var buffer = new byte[1024 * 64];
            long received = 0;
            long lastReport = 0;

            while (true)
            {
                int read = await stream.ReadAsync(buffer, ct);
                if (read <= 0) break;

                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;

                var now = Environment.TickCount64;
                if (now - lastReport >= 120)
                {
                    lastReport = now;
                    double pct = Math.Clamp(received * 100.0 / total, 0, 99);
                    progress?.Report(new ModelProgress("downloading", spec.DisplayName, pct, received, total));
                }
            }

            await file.FlushAsync(ct);
            file.Close();

            if (File.Exists(modelPath)) File.Delete(modelPath);
            File.Move(partPath, modelPath);
            AppLog.Write("Whisper", $"Model downloaded: {spec.FileName} ({received / (1024 * 1024)} MB)");
        }
        catch
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
            throw;
        }
    }

    public async Task<TranscriptionResult> TranscribeAsync(float[] samples, CancellationToken ct = default)
    {
        if (samples.Length == 0)
            return new TranscriptionResult(string.Empty, "");

        await EnsureReadyAsync(null, ct);

        await _transcribeLock.WaitAsync(ct);
        try
        {
            var processor = _processor!;
            var sb = new StringBuilder();
            string detectedLang = "";

            await Task.Run(async () =>
            {
                await foreach (var segment in processor.ProcessAsync(samples, ct))
                {
                    if (string.IsNullOrEmpty(detectedLang) && !string.IsNullOrWhiteSpace(segment.Language))
                        detectedLang = segment.Language.Trim();

                    var text = segment.Text?.Trim();
                    if (string.IsNullOrEmpty(text)) continue;

                    if (segment.NoSpeechProbability > 0.52f) continue;
                    if (IsSilenceArtifact(text)) continue;
                    if (text.Contains('♪') || text.Contains('♫')) continue;

                    var stripped = text.Trim('.', ',', '!', '?', '…', ' ', '"', '\'');
                    if (segment.NoSpeechProbability > 0.25f && ShortNoiseTokens.Contains(stripped))
                        continue;

                    if (sb.Length > 0) sb.Append(' ');
                    sb.Append(text);
                }
            }, ct);

            var final = sb.ToString().Trim();
            if (IsSilenceArtifact(final))
                final = string.Empty;

            GC.Collect(1, GCCollectionMode.Optimized, blocking: false);

            return new TranscriptionResult(final, detectedLang);
        }
        finally
        {
            _transcribeLock.Release();
        }
    }

    private static bool IsSilenceArtifact(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        foreach (var artifact in SilenceArtifacts)
        {
            if (text.Equals(artifact, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public async Task UnloadAsync()
    {
        if (_processor is null && _factory is null) return;

        await _loadLock.WaitAsync();
        await _transcribeLock.WaitAsync();
        try
        {
            if (_processor is null && _factory is null) return;
            UnloadInternal();
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            AppLog.Write("Whisper", "Model auto-unloaded (idle)");
        }
        finally
        {
            _transcribeLock.Release();
            _loadLock.Release();
        }
    }

    private void UnloadInternal()
    {
        _processor?.Dispose();
        _factory?.Dispose();
        _processor = null;
        _factory = null;
        ActiveRuntime = null;
        GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
    }

    public void Dispose()
    {
        UnloadInternal();
        _loadLock.Dispose();
        _transcribeLock.Dispose();
    }
}
