using System;
using System.Collections.Generic;

namespace MNN.Unity
{
    public enum MNNVisualSpeechActivityState { WaitingForVideo, FacingAway, Quiet, Speaking, MouthNotVisible }

    /// <summary>Timestamped visual VAD evidence for one automatically selected face.
    /// Mouth changes must exceed registered upper-face and cheek motion; uniform lighting shifts do not count.
    /// Thresholds are conservative heuristics, not a calibrated lip-reading/3D-pose model.</summary>
    public sealed class MNNVisualSpeechActivity
    {
        private readonly object _gate = new object();
        private readonly Queue<Motion> _motion = new Queue<Motion>();
        private readonly Queue<Facing> _facing = new Queue<Facing>();
        private readonly Queue<(double Time, float[] Crop)> _recent = new Queue<(double, float[])>();
        private float[] _previous;
        private string _track;
        private double _previousTime;

        public void Observe(float[] crop, double capturedAt, string track)
        {
            if (crop == null || crop.Length != 112 * 112) throw new ArgumentException("Supply a normalized 112x112 face crop.", nameof(crop));
            Validate(capturedAt, track);
            foreach (float value in crop) if (float.IsNaN(value) || float.IsInfinity(value)) throw new ArgumentException("Crop must be finite.", nameof(crop));
            lock (_gate)
            {
                Track(track);
                if (_previous != null && capturedAt <= _previousTime) return;
                while (_recent.Count > 0 && capturedAt - _recent.Peek().Time > .22) _recent.Dequeue();
                double motion = _previous != null && capturedAt - _previousTime <= .12 ? MouthMotion(crop, _previous) : 0;
                bool active = motion >= .025;
                if (!active && motion > 0 && _recent.Count > 0 && capturedAt - _recent.Peek().Time >= .10)
                {
                    // Small current changes can add up to articulation. A stopped
                    // mouth cannot keep renewing activity from the older reference.
                    active = MouthMotion(crop, _recent.Peek().Crop) >= .025;
                }
                _previous = (float[])crop.Clone(); _previousTime = capturedAt;
                while (_recent.Count >= 16) _recent.Dequeue();
                _recent.Enqueue((capturedAt, _previous));
                while (_motion.Count >= 160) _motion.Dequeue();
                _motion.Enqueue(new Motion(capturedAt, active));
            }
        }

        public void ObserveFacing(float confidence, double capturedAt, string track) => ObserveFacing(confidence, capturedAt, track, true);

        public void ObserveFacing(float confidence, double capturedAt, string track, bool mouthInFrame)
        {
            Validate(capturedAt, track);
            if (float.IsNaN(confidence) || confidence < 0 || confidence > 1) throw new ArgumentOutOfRangeException(nameof(confidence));
            lock (_gate)
            {
                Track(track);
                if (_facing.Count > 0 && capturedAt <= _lastFacingTime) return;
                while (_facing.Count >= 64) _facing.Dequeue();
                _facing.Enqueue(new Facing(capturedAt, confidence, mouthInFrame)); _lastFacingTime = capturedAt;
            }
        }
        private double _lastFacingTime;

        public MNNVisualSpeechActivityState GetState(double audioCapturedAt) => GetState(audioCapturedAt, null);

        /// <summary>Atomically match the presence-confirmed track to the mouth-motion history.</summary>
        public MNNVisualSpeechActivityState GetState(double audioCapturedAt, string expectedTrack, bool requireFacing = true)
        {
            TryGetState(audioCapturedAt, expectedTrack, requireFacing, out var state);
            return state;
        }

        /// <summary>False means there is no fresh geometry for the expected track, not permission for audio fallback.</summary>
        public bool TryGetState(double audioCapturedAt, string expectedTrack, bool requireFacing, out MNNVisualSpeechActivityState state)
        {
            MNNPresenceOptions.RequireTime(audioCapturedAt, nameof(audioCapturedAt));
            state = MNNVisualSpeechActivityState.WaitingForVideo;
            lock (_gate)
            {
                if (expectedTrack != null && expectedTrack != _track) return false;
                double nearestVideo = double.PositiveInfinity, nearestFacing = double.PositiveInfinity;
                Facing facing = default; int moving = 0; double lastMovement = double.PositiveInfinity;
                foreach (var sample in _motion)
                {
                    double age = audioCapturedAt - sample.Time;
                    if (age < -.08) continue;
                    nearestVideo = Math.Min(nearestVideo, Math.Abs(age));
                    if (sample.Active && age <= .5)
                    { ++moving; lastMovement = Math.Min(lastMovement, Math.Abs(age)); }
                }
                foreach (var sample in _facing)
                {
                    double age = audioCapturedAt - sample.Time;
                    if (age < -.08 || age > .75 || Math.Abs(age) >= nearestFacing) continue;
                    nearestFacing = Math.Abs(age); facing = sample;
                }
                if (double.IsPositiveInfinity(nearestFacing)) return false;
                if (!facing.MouthInFrame) state = MNNVisualSpeechActivityState.MouthNotVisible;
                else if (nearestVideo > .32) state = MNNVisualSpeechActivityState.WaitingForVideo;
                else if (requireFacing && facing.Confidence < .35) state = MNNVisualSpeechActivityState.FacingAway;
                else state = moving >= 2 && lastMovement <= .3 ? MNNVisualSpeechActivityState.Speaking : MNNVisualSpeechActivityState.Quiet;
                return true;
            }
        }

        public void Clear() { lock (_gate) Track(null); }
        private void Track(string track)
        {
            if (_track == track) return;
            _track = track; _previous = null; _recent.Clear(); _motion.Clear(); _facing.Clear(); _previousTime = _lastFacingTime = 0;
        }
        private static void Validate(double time, string track)
        {
            MNNPresenceOptions.RequireTime(time, nameof(time));
            if (string.IsNullOrWhiteSpace(track)) throw new ArgumentException("Supply a target track.", nameof(track));
        }
        private static void FindTranslation(float[] next, float[] previous, out int dx, out int dy, out double lighting)
        {
            dx = dy = 0; lighting = 0;
            double best = double.PositiveInfinity;
            for (int y = -4; y <= 4; ++y)
                for (int x = -4; x <= 4; ++x)
                {
                    double light = Difference(next, previous, 26, 28, 86, 64, x, y, 0, false);
                    double error = Difference(next, previous, 26, 28, 86, 64, x, y, light, true) + (Math.Abs(x) + Math.Abs(y)) * .00001;
                    if (error >= best) continue;
                    best = error; dx = x; dy = y; lighting = light;
                }
        }
        private static double MouthMotion(float[] next, float[] previous)
        {
            FindTranslation(next, previous, out int dx, out int dy, out double lighting);
            double upper = Difference(next, previous, 26, 28, 86, 64, dx, dy, lighting, true);
            double cheeks = Math.Max(Difference(next, previous, 20, 76, 32, 104, dx, dy, lighting, true),
                Difference(next, previous, 80, 76, 92, 104, dx, dy, lighting, true));
            double mouth = Difference(next, previous, 34, 76, 78, 104, dx, dy, lighting, true);
            return mouth > Math.Max(upper, cheeks) * 1.8 + .01 ? mouth : 0;
        }
        private static double Difference(float[] next, float[] previous, int left, int top, int right, int bottom, int dx, int dy, double lighting, bool absolute)
        {
            double sum = 0;
            for (int y = top; y < bottom; ++y)
                for (int x = left; x < right; ++x)
                { double change = next[y * 112 + x] - previous[(y + dy) * 112 + x + dx] - lighting; sum += absolute ? Math.Abs(change) : change; }
            return sum / ((right - left) * (bottom - top));
        }
        private readonly struct Motion
        {
            internal readonly double Time; internal readonly bool Active;
            internal Motion(double time, bool active) { Time = time; Active = active; }
        }
        private readonly struct Facing
        {
            internal readonly double Time; internal readonly float Confidence;
            internal readonly bool MouthInFrame;
            internal Facing(double time, float confidence, bool mouthInFrame)
            { Time = time; Confidence = confidence; MouthInFrame = mouthInFrame; }
        }
    }
}
