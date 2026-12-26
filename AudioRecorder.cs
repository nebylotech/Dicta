using NAudio.Wave;

namespace Dicta;

internal sealed class AudioRecorder : IDisposable
{
    public const int SampleRate = 16000;
    private const int FftSize = 512;

    private readonly object _lock = new();
    private readonly List<float> _samples = new(SampleRate * 15);
    private readonly float[] _ring = new float[FftSize];
    private int _ringPos;
    private float _peakRms;
    private DateTime _startedAt;
    private WaveIn? _waveIn;
    private bool _recording;
    private long _lastLevelTick;

    public event Action<float, float[]>? LevelsUpdated;

    public bool IsRecording => _recording;
    public TimeSpan Elapsed => _recording ? DateTime.UtcNow - _startedAt : TimeSpan.Zero;

    public (float[] Samples, float PeakRms, int SampleCount) GetSnapshot()
    {
        lock (_lock)
        {
            if (!_recording || _samples.Count == 0)
                return ([], 0f, 0);
            return (_samples.ToArray(), _peakRms, _samples.Count);
        }
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_recording) return;
            _samples.Clear();
            Array.Clear(_ring);
            _ringPos = 0;
            _peakRms = 0;
            _lastLevelTick = 0;

            var waveIn = new WaveIn
            {
                WaveFormat = new WaveFormat(SampleRate, 16, 1),
                BufferMilliseconds = 30
            };
            waveIn.DataAvailable += OnDataAvailable;
            waveIn.RecordingStopped += OnRecordingStopped;

            _waveIn = waveIn;
            _startedAt = DateTime.UtcNow;
            _recording = true;
            waveIn.StartRecording();
        }
    }

    public (float[] Samples, float PeakRms, TimeSpan Duration) Stop()
    {
        WaveIn? toStop;
        lock (_lock)
        {
            if (!_recording)
                return ([], 0f, TimeSpan.Zero);

            _recording = false;
            toStop = _waveIn;
            _waveIn = null;
        }

        if (toStop is not null)
        {
            try
            {
                toStop.StopRecording();
            }
            catch
            {
            }
            toStop.DataAvailable -= OnDataAvailable;
            toStop.RecordingStopped -= OnRecordingStopped;
            toStop.Dispose();
        }

        lock (_lock)
        {
            var data = _samples.ToArray();
            var duration = TimeSpan.FromSeconds(data.Length / (double)SampleRate);
            var peak = _peakRms;
            _samples.Clear();
            return (data, peak, duration);
        }
    }

    public static (float[] Samples, float GainApplied, float OrigPeak, bool HasSpeech, float SpeechMs) PrepareForWhisper(float[] raw)
    {
        if (raw.Length < SampleRate / 5)
            return ([], 1f, 0f, false, 0f);

        const int frameLen = SampleRate / 50;
        int frameCount = raw.Length / frameLen;
        if (frameCount == 0)
            return ([], 1f, 0f, false, 0f);

        var frameRms = new float[frameCount];
        float peak = 0f;
        for (int f = 0; f < frameCount; f++)
        {
            int offset = f * frameLen;
            double sumSq = 0;
            for (int i = 0; i < frameLen; i++)
            {
                float v = raw[offset + i];
                float a = MathF.Abs(v);
                if (a > peak) peak = a;
                sumSq += v * v;
            }
            frameRms[f] = MathF.Sqrt((float)(sumSq / frameLen));
        }

        if (peak < 0.0055f)
            return ([], 1f, peak, false, 0f);

        var sorted = (float[])frameRms.Clone();
        Array.Sort(sorted);
        float noiseFloor = sorted[Math.Max(0, sorted.Length / 4)];
        float p90 = sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * 0.90))];

        float speechThreshold = MathF.Max(0.0042f, noiseFloor * 2.8f);
        int activeFrames = 0;
        int firstActive = -1;
        int lastActive = -1;

        for (int f = 0; f < frameCount; f++)
        {
            if (frameRms[f] >= speechThreshold)
            {
                activeFrames++;
                if (firstActive < 0) firstActive = f;
                lastActive = f;
            }
        }

        float speechMs = activeFrames * 20f;
        bool hasSpeech = activeFrames >= 7 && p90 >= 0.0045f && firstActive >= 0;
        if (!hasSpeech)
            return ([], 1f, peak, false, speechMs);

        int padSamples = SampleRate * 160 / 1000;
        int start = Math.Max(0, firstActive * frameLen - padSamples);
        int end = Math.Min(raw.Length - 1, (lastActive + 1) * frameLen + padSamples);

        int len = Math.Max(1, end - start + 1);
        var trimmed = new float[len];
        Array.Copy(raw, start, trimmed, 0, len);

        double mean = 0;
        for (int i = 0; i < len; i++) mean += trimmed[i];
        float dc = (float)(mean / len);

        double postSumSq = 0;
        float postPeak = 0f;
        for (int i = 0; i < len; i++)
        {
            float v = trimmed[i] - dc;
            trimmed[i] = v;
            postSumSq += v * v;
            float a = MathF.Abs(v);
            if (a > postPeak) postPeak = a;
        }

        float rms = MathF.Sqrt((float)(postSumSq / len));
        if (rms < 1e-5f || postPeak < 1e-5f)
            return ([], 1f, peak, false, speechMs);

        float gainByRms = 0.10f / rms;
        float gainByPeak = 0.85f / postPeak;
        float gain = Math.Clamp(MathF.Min(gainByRms, gainByPeak), 1f, 12f);

        if (gain > 1.05f)
        {
            for (int i = 0; i < len; i++)
            {
                float boosted = trimmed[i] * gain;
                trimmed[i] = MathF.Abs(boosted) > 0.90f ? MathF.Tanh(boosted) : boosted;
            }
        }

        return (trimmed, gain, peak, true, speechMs);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        var sampleCount = e.BytesRecorded / 2;
        if (sampleCount <= 0) return;

        double sumSq = 0;
        float[]? snapshot = null;
        bool emit = false;

        lock (_lock)
        {
            if (!_recording) return;

            for (int i = 0; i < sampleCount; i++)
            {
                short s = (short)(e.Buffer[i * 2] | (e.Buffer[i * 2 + 1] << 8));
                float f = s / 32768f;
                _samples.Add(f);
                _ring[_ringPos] = f;
                _ringPos = (_ringPos + 1) % FftSize;
                sumSq += f * f;
            }

            float rms = (float)Math.Sqrt(sumSq / sampleCount);
            if (rms > _peakRms) _peakRms = rms;

            var now = Environment.TickCount64;
            if (now - _lastLevelTick >= 24)
            {
                _lastLevelTick = now;
                emit = true;
                snapshot = new float[FftSize];
                for (int i = 0; i < FftSize; i++)
                {
                    snapshot[i] = _ring[(_ringPos + i) % FftSize];
                }
            }
        }

        if (emit && snapshot is not null)
        {
            float chunkRms = (float)Math.Sqrt(sumSq / sampleCount);
            float db = chunkRms > 1e-6f ? 20f * MathF.Log10(chunkRms) : -90f;
            float norm = Math.Clamp((db + 64f) / 36f, 0f, 1f);
            norm = MathF.Pow(norm, 0.72f);
            var bands = ComputeBands(snapshot);
            LevelsUpdated?.Invoke(norm, bands);
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
        {
            AppLog.Write("Warn", $"Audio recording stopped with error: {e.Exception.Message}");
        }
    }

    private static float[] ComputeBands(float[] timeDomain)
    {
        var real = new float[FftSize];
        var imag = new float[FftSize];
        for (int i = 0; i < FftSize; i++)
        {
            float hann = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));
            real[i] = timeDomain[i] * hann;
        }

        int bits = (int)Math.Log2(FftSize);
        for (int i = 0; i < FftSize; i++)
        {
            int j = ReverseBits(i, bits);
            if (j > i)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imag[i], imag[j]) = (imag[j], imag[i]);
            }
        }

        for (int len = 2; len <= FftSize; len <<= 1)
        {
            float angle = -2f * MathF.PI / len;
            float wLenR = MathF.Cos(angle);
            float wLenI = MathF.Sin(angle);
            int half = len >> 1;

            for (int i = 0; i < FftSize; i += len)
            {
                float wR = 1f, wI = 0f;
                for (int k = 0; k < half; k++)
                {
                    int even = i + k;
                    int odd = even + half;
                    float tR = wR * real[odd] - wI * imag[odd];
                    float tI = wR * imag[odd] + wI * real[odd];
                    real[odd] = real[even] - tR;
                    imag[odd] = imag[even] - tI;
                    real[even] += tR;
                    imag[even] += tI;

                    float nextWR = wR * wLenR - wI * wLenI;
                    wI = wR * wLenI + wI * wLenR;
                    wR = nextWR;
                }
            }
        }

        int[][] ranges =
        [
            [2, 4], [4, 6], [6, 9], [9, 13],
            [13, 18], [18, 25], [25, 34], [34, 46],
            [46, 62], [62, 84], [84, 114], [114, 160]
        ];

        var bands = new float[12];
        for (int b = 0; b < 12; b++)
        {
            int s = ranges[b][0];
            int e = Math.Min(ranges[b][1], FftSize / 2);
            float acc = 0;
            int cnt = 0;
            for (int i = s; i < e; i++)
            {
                float mag = MathF.Sqrt(real[i] * real[i] + imag[i] * imag[i]) / (FftSize * 0.25f);
                acc += mag;
                cnt++;
            }
            float avg = cnt > 0 ? acc / cnt : 0f;
            float db = avg > 1e-6f ? 20f * MathF.Log10(avg) : -90f;
            float norm = Math.Clamp((db + 66f) / 40f, 0f, 1f);
            bands[b] = MathF.Pow(norm, 0.72f);
        }
        return bands;
    }

    private static int ReverseBits(int value, int bits)
    {
        int result = 0;
        for (int i = 0; i < bits; i++)
        {
            result = (result << 1) | (value & 1);
            value >>= 1;
        }
        return result;
    }

    public void Dispose()
    {
        Stop();
    }
}
