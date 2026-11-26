using System;
using System.Collections.Generic;

namespace MNN.Unity
{
    /// <summary>Bounded history of real target crops. Only short gaps bracketed by the same track are resampled.</summary>
    public sealed class MNNVisualSpeechBuffer
    {
        private const int Pixels = 112 * 112;
        private const double EdgeTolerance = .060;
        private const double MaximumInteriorGap = .180;
        private readonly object _gate = new object();
        private readonly Queue<Frame> _frames = new Queue<Frame>();
        private readonly int _capacity;
        private string _track;
        private double _lastTime = double.NegativeInfinity;

        public MNNVisualSpeechBuffer(int capacity = 800)
        {
            if (capacity < 75 || capacity > 1600) throw new ArgumentOutOfRangeException(nameof(capacity));
            _capacity = capacity;
        }

        public void Add(float[] normalizedCrop, double capturedAt, string track)
        {
            if (normalizedCrop == null || normalizedCrop.Length != Pixels) throw new ArgumentException("Supply one normalized 112x112 crop.", nameof(normalizedCrop));
            if (string.IsNullOrWhiteSpace(track)) throw new ArgumentException("Supply a stable target track.", nameof(track));
            MNNPresenceOptions.RequireTime(capturedAt, nameof(capturedAt));
            foreach (float value in normalizedCrop)
                if (float.IsNaN(value) || float.IsInfinity(value)) throw new ArgumentException("Crop must be finite.", nameof(normalizedCrop));
            lock (_gate)
            {
                if (capturedAt <= _lastTime) return;
                if (_track != track) _frames.Clear();
                _track = track; _lastTime = capturedAt;
                while (_frames.Count >= _capacity) _frames.Dequeue();
                _frames.Enqueue(new Frame((float[])normalizedCrop.Clone(), capturedAt));
            }
        }

        public MNNVisualSpeechFrames Read(double startedAt, int samples, string track)
        {
            MNNPresenceOptions.RequireTime(startedAt, nameof(startedAt));
            if (samples < 640 || samples > 48000) return null;
            int count = samples * 25 / 16000;
            lock (_gate)
            {
                if (track == null || track != _track || _frames.Count == 0) return null;
                var history = _frames.ToArray();
                var output = new float[count * Pixels];
                int cursor = 0;
                for (int i = 0; i < count; ++i)
                {
                    double time = startedAt + i / 25.0;
                    while (cursor + 1 < history.Length && Math.Abs(history[cursor + 1].Time - time) < Math.Abs(history[cursor].Time - time)) ++cursor;
                    if (Math.Abs(history[cursor].Time - time) > EdgeTolerance)
                    {
                        int before = history[cursor].Time <= time ? cursor : cursor - 1;
                        if (before < 0 || before + 1 >= history.Length ||
                            history[before + 1].Time - history[before].Time > MaximumInteriorGap) return null;
                    }
                    Array.Copy(history[cursor].Pixels, 0, output, i * Pixels, Pixels);
                }
                return new MNNVisualSpeechFrames(output, count, startedAt, track);
            }
        }

        public void Clear()
        {
            lock (_gate) { _frames.Clear(); _track = null; _lastTime = double.NegativeInfinity; }
        }

        private readonly struct Frame
        {
            internal readonly float[] Pixels;
            internal readonly double Time;
            internal Frame(float[] pixels, double time) { Pixels = pixels; Time = time; }
        }
    }
}
