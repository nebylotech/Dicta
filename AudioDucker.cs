using System.IO;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Dicta;

internal sealed class AudioDucker : IDisposable
{
    private const float DuckFactor = 0.18f;
    private static readonly uint OwnPid = (uint)Environment.ProcessId;

    private readonly object _lock = new();
    private static readonly string JournalPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dicta", "duck.journal");

    private static void WriteJournal(IEnumerable<(AudioSessionControl Session, float OriginalVolume)> items)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(JournalPath)!);
            var lines = new List<string>();
            foreach (var (s, v) in items)
            {
                try { lines.Add($"{s.GetProcessID}|{v.ToString(System.Globalization.CultureInfo.InvariantCulture)}"); } catch { }
            }
            File.WriteAllLines(JournalPath, lines);
        }
        catch { }
    }

    private static void ClearJournal()
    {
        try { File.Delete(JournalPath); } catch { }
    }

    private static void ForEachSession(Func<uint, float, float?> apply)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (device)
                {
                    var sessions = device.AudioSessionManager?.Sessions;
                    if (sessions is null) continue;
                    for (int i = 0; i < sessions.Count; i++)
                    {
                        using var s = sessions[i];
                        try
                        {
                            if (s.GetProcessID == OwnPid) continue;
                            var v = apply(s.GetProcessID, s.SimpleAudioVolume.Volume);
                            if (v.HasValue) s.SimpleAudioVolume.Volume = Math.Clamp(v.Value, 0f, 1f);
                        }
                        catch { }
                    }
                }
            }
        }
        catch { }
    }

    public static void RecoverFromCrash()
    {
        try
        {
            if (!File.Exists(JournalPath)) return;
            var saved = new Dictionary<uint, float>();
            foreach (var line in File.ReadAllLines(JournalPath))
            {
                var p = line.Split('|');
                if (p.Length == 2 && uint.TryParse(p[0], out var pid) &&
                    float.TryParse(p[1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var vol))
                    saved[pid] = vol;
            }
            ForEachSession((pid, _) => saved.TryGetValue(pid, out var v) ? v : null);
            AppLog.Write("Audio", $"Recovered volumes after unclean exit ({saved.Count} session(s))");
        }
        finally { ClearJournal(); }
    }

    public static void ResetAllTo100() => ForEachSession((_, vol) => vol < 1f ? 1f : null);
    private readonly List<(AudioSessionControl Session, float OriginalVolume)> _ducked = [];
    private CancellationTokenSource? _fadeCts;
    private bool _isDucked;

    public void Duck()
    {
        CancellationToken ct;
        List<(AudioSessionControl Session, float OriginalVolume)> snapshot;

        lock (_lock)
        {
            if (_isDucked) return;
            _fadeCts?.Cancel();
            _fadeCts = new CancellationTokenSource();
            ct = _fadeCts.Token;

            _ducked.Clear();

            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var sessions = device.AudioSessionManager?.Sessions;
                if (sessions is null) return;

                for (int i = 0; i < sessions.Count; i++)
                {
                    AudioSessionControl? session = null;
                    try
                    {
                        session = sessions[i];
                        if (session.GetProcessID == OwnPid)
                        {
                            session.Dispose();
                            continue;
                        }

                        if (session.State == AudioSessionState.AudioSessionStateExpired)
                        {
                            session.Dispose();
                            continue;
                        }

                        var vol = session.SimpleAudioVolume;
                        if (vol.Mute)
                        {
                            session.Dispose();
                            continue;
                        }

                        float orig = vol.Volume;
                        if (orig <= 0.01f)
                        {
                            session.Dispose();
                            continue;
                        }

                        _ducked.Add((session, orig));
                    }
                    catch
                    {
                        session?.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Write("Warn", $"Audio ducking enumerate failed: {ex.Message}");
                return;
            }

            if (_ducked.Count == 0) return;
            _isDucked = true;
            snapshot = [.. _ducked];
            WriteJournal(snapshot);
        }

        AppLog.Write("Audio", $"Ducking {snapshot.Count} active audio session(s)");
        _ = FadeAsync(snapshot, ducking: true, ct);
    }

    public void PulseDuck(Action? playWhileDucked = null, int holdMs = 340)
    {
        Duck();
        _ = Task.Run(async () =>
        {
            await Task.Delay(70);
            playWhileDucked?.Invoke();
            await Task.Delay(holdMs);
            Restore();
        });
    }

    public void Restore()
    {
        List<(AudioSessionControl Session, float OriginalVolume)> toRestore;

        lock (_lock)
        {
            _fadeCts?.Cancel();
            _fadeCts = null;

            if (!_isDucked || _ducked.Count == 0)
            {
                DisposeSessionsLocked();
                _isDucked = false;
                return;
            }

            _isDucked = false;
            toRestore = [.. _ducked];
            _ducked.Clear();
        }

        _ = Task.Run(async () =>
        {
            const int steps = 22;
            const int stepMs = 18;
            for (int step = 1; step <= steps; step++)
            {
                float t = step / (float)steps;
                float eased = 0.5f - 0.5f * MathF.Cos(t * MathF.PI);
                foreach (var (session, orig) in toRestore)
                {
                    try
                    {
                        float start = orig * DuckFactor;
                        session.SimpleAudioVolume.Volume = Math.Clamp(start + (orig - start) * eased, 0f, 1f);
                    }
                    catch { }
                }
                if (step < steps) await Task.Delay(stepMs);
            }

            foreach (var (session, orig) in toRestore)
            {
                try { session.SimpleAudioVolume.Volume = Math.Clamp(orig, 0f, 1f); } catch { }
                try { session.Dispose(); } catch { }
            }
            ClearJournal();
        });
    }

    private static async Task FadeAsync(
        List<(AudioSessionControl Session, float OriginalVolume)> items,
        bool ducking,
        CancellationToken ct)
    {
        const int steps = 16;
        const int stepMs = 16;

        try
        {
            for (int step = 1; step <= steps; step++)
            {
                if (ct.IsCancellationRequested) return;
                float t = step / (float)steps;
                float eased = 0.5f - 0.5f * MathF.Cos(t * MathF.PI);
                foreach (var (session, orig) in items)
                {
                    try
                    {
                        float target = ducking ? orig * DuckFactor : orig;
                        float start = ducking ? orig : orig * DuckFactor;
                        session.SimpleAudioVolume.Volume = Math.Clamp(start + (target - start) * eased, 0f, 1f);
                    }
                    catch { }
                }
                if (step < steps) await Task.Delay(stepMs, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void DisposeSessionsLocked()
    {
        foreach (var (session, _) in _ducked)
        {
            try { session.Dispose(); } catch { }
        }
        _ducked.Clear();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _fadeCts?.Cancel();
            _fadeCts = null;
            foreach (var (session, orig) in _ducked)
            {
                try { session.SimpleAudioVolume.Volume = Math.Clamp(orig, 0f, 1f); } catch { }
                try { session.Dispose(); } catch { }
            }
            _ducked.Clear();
            _isDucked = false;
            ClearJournal();
        }
    }
}
