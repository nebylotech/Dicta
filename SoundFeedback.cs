using System.IO;
using System.Media;

namespace Dicta;

internal sealed class SoundFeedback : IDisposable
{
    private readonly SoundPlayer? _start;
    private readonly SoundPlayer? _stop;
    private readonly SoundPlayer? _error;

    public SoundFeedback()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "sounds");
        _start = Load(Path.Combine(dir, "start.wav"));
        _stop = Load(Path.Combine(dir, "stop.wav"));
        _error = Load(Path.Combine(dir, "error.wav"));
    }

    public void PlayStart() => Play(_start);
    public void PlayStop() => Play(_stop);
    public void PlayError() => Play(_error);

    private static SoundPlayer? Load(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            var player = new SoundPlayer(path);
            player.Load();
            return player;
        }
        catch (Exception ex)
        {
            AppLog.Write("Warn", $"Could not load sound {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    private static void Play(SoundPlayer? player)
    {
        if (player is null) return;
        try
        {
            player.Play();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        _start?.Dispose();
        _stop?.Dispose();
        _error?.Dispose();
    }
}
