using System;
using System.Diagnostics;

namespace MNN.Unity
{
    /// <summary>One capture writer and independent UI readers; never consumes the inference queue.</summary>
    public sealed class MNNMicrophoneMonitor
    {
        public const int PointCount = 64;
        public const double FreshSeconds = 1;
        private readonly object _sync = new object();
        private readonly float[] _points = new float[PointCount];
        private long _frames, _ticks;
        private float _rms, _peak;

        public void Reset()
        {
            lock (_sync)
            {
                _frames = _ticks = 0;
                _rms = _peak = 0;
                Array.Clear(_points, 0, _points.Length);
            }
        }

        public void Publish(float[] samples, int offset, int count, int channels, long nowTicks) =>
            Publish(new ReadOnlySpan<float>(samples, offset, count), channels, nowTicks);

        public void Publish(ReadOnlySpan<float> samples, int channels, long nowTicks)
        {
            if (channels < 1 || samples.Length == 0 || samples.Length % channels != 0) return;
            lock (_sync)
            {
                double energy = 0;
                float peak = 0;
                for (int i = 0; i < samples.Length; ++i)
                {
                    float value = samples[i];
                    if (float.IsNaN(value) || float.IsInfinity(value)) value = 0;
                    energy += (double)value * value;
                    peak = Math.Max(peak, Math.Abs(value));
                }
                int frames = samples.Length / channels;
                for (int i = 0; i < PointCount; ++i)
                {
                    int frame = i * frames / PointCount;
                    // Keep the strongest channel: opposite-phase stereo must not hide live input.
                    float value = 0;
                    for (int c = 0; c < channels; ++c)
                    {
                        float sample = samples[frame * channels + c];
                        if (!float.IsNaN(sample) && !float.IsInfinity(sample) && Math.Abs(sample) > Math.Abs(value)) value = sample;
                    }
                    _points[i] = value;
                }
                _rms = (float)Math.Sqrt(energy / samples.Length);
                _peak = peak;
                _frames += frames;
                _ticks = nowTicks;
            }
        }

        public MNNMicrophoneSnapshot Read(float[] waveform, long nowTicks)
        {
            if (waveform == null || waveform.Length != PointCount) throw new ArgumentException("Supply 64 microphone waveform points.", nameof(waveform));
            lock (_sync)
            {
                double age = _frames == 0 ? double.PositiveInfinity : Math.Max(0, (nowTicks - _ticks) / (double)Stopwatch.Frequency);
                bool fresh = age <= FreshSeconds;
                if (fresh) Array.Copy(_points, waveform, PointCount);
                else Array.Clear(waveform, 0, PointCount);
                return new MNNMicrophoneSnapshot(_frames, age, fresh ? _rms : 0, fresh ? _peak : 0);
            }
        }
    }

    public readonly struct MNNMicrophoneSnapshot
    {
        public readonly long Frames;
        public readonly double AgeSeconds;
        public readonly float Rms, Peak;
        public bool IsFresh => Frames > 0 && AgeSeconds <= MNNMicrophoneMonitor.FreshSeconds;
        public MNNMicrophoneSnapshot(long frames, double ageSeconds, float rms, float peak)
        { Frames = frames; AgeSeconds = ageSeconds; Rms = rms; Peak = peak; }
    }
}
