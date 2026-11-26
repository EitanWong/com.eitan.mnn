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
        private const double TimestampRoundingTolerance = .000001;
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
            var ownedCrop = (float[])normalizedCrop.Clone();
            foreach (float value in ownedCrop)
                if (float.IsNaN(value) || float.IsInfinity(value)) throw new ArgumentException("Crop must be finite.", nameof(normalizedCrop));
            lock (_gate)
            {
                if (capturedAt <= _lastTime) return;
                if (_track != track) _frames.Clear();
                _track = track; _lastTime = capturedAt;
                while (_frames.Count >= _capacity) _frames.Dequeue();
                _frames.Enqueue(new Frame(ownedCrop, capturedAt));
            }
        }

        public MNNVisualSpeechFrames Read(double startedAt, int samples, string track)
        {
            MNNPresenceOptions.RequireTime(startedAt, nameof(startedAt));
            if (samples < 640 || samples > 48000) return null;
            int count = samples * 25 / 16000;
            Frame[] history;
            lock (_gate)
            {
                if (track == null || track != _track || _frames.Count == 0) return null;
                if (_frames.Peek().Time - startedAt > EdgeTolerance ||
                    startedAt + (count - 1) / 25.0 - _lastTime > EdgeTolerance) return null;
                history = _frames.ToArray();
            }
            // The snapshot holds immutable crops, so capture is free to advance while we assemble the window.
            Span<int> indices = stackalloc int[count];
            if (!TryAlign(history, startedAt, indices)) return null;
            var output = new float[count * Pixels];
            for (int i = 0; i < count; ++i)
                Array.Copy(history[indices[i]].Pixels, 0, output, i * Pixels, Pixels);
            return MNNVisualSpeechFrames.TakeValidatedCrops(output, count, startedAt, track);
        }

        private static bool TryAlign(Frame[] history, double startedAt, Span<int> indices)
        {
            int cursor = 0;
            for (int i = 0; i < indices.Length; ++i)
            {
                double time = startedAt + i / 25.0;
                while (cursor + 1 < history.Length && Math.Abs(history[cursor + 1].Time - time) < Math.Abs(history[cursor].Time - time)) ++cursor;
                indices[i] = cursor;
                if (Math.Abs(history[cursor].Time - time) <= TimestampRoundingTolerance) continue;
                int before = history[cursor].Time <= time ? cursor : cursor - 1;
                if (before >= 0 && before + 1 < history.Length &&
                    history[before + 1].Time - history[before].Time > MaximumInteriorGap) return false;
            }
            return true;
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
