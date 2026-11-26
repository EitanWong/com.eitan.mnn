using System;
using System.Collections.Generic;

namespace MNN.Unity
{
    /// <summary>Single-owner geometric face continuity. Uses prominence and frame center with a stable, delayed handover.
    /// Crossing/ambiguous matches invalidate the track. Geometry is not biometric identity.</summary>
    public sealed class MNNFaceTargetTracker
    {
        private readonly string _session = Guid.NewGuid().ToString("N");
        private readonly float _minimumScore;
        private readonly double _maximumGap;
        private MNNDetection _previous;
        private double _lastSeen, _lastTime;
        private long _sequence;
        private MNNDetection _challenger;
        private double _challengerSince;
        public string TrackId { get; private set; }

        public MNNFaceTargetTracker(float minimumScore = .6f, double maximumGapSeconds = .75)
        {
            if (float.IsNaN(minimumScore) || minimumScore < 0 || minimumScore > 1) throw new ArgumentOutOfRangeException(nameof(minimumScore));
            MNNPresenceOptions.RequireTime(maximumGapSeconds, nameof(maximumGapSeconds));
            if (maximumGapSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(maximumGapSeconds));
            _minimumScore = minimumScore;
            _maximumGap = maximumGapSeconds;
        }

        public int Select(IReadOnlyList<MNNDetection> faces, double capturedAt) => SelectCore(faces, capturedAt, 0, 0, false);

        /// <summary>Face area estimates relative distance; center position and confidence rank prominence.
        /// A clearly stronger challenger must persist for 600 ms before taking over a continuous track.</summary>
        public int Select(IReadOnlyList<MNNDetection> faces, double capturedAt, int imageWidth, int imageHeight)
            => Select(faces, capturedAt, imageWidth, imageHeight, false);

        public int Select(IReadOnlyList<MNNDetection> faces, double capturedAt, int imageWidth, int imageHeight, bool protectSpeakingTarget)
            => Select(faces, capturedAt, imageWidth, imageHeight, protectSpeakingTarget, null);

        private int Select(IReadOnlyList<MNNDetection> faces, double capturedAt, int imageWidth, int imageHeight,
            bool protectSpeakingTarget, Predicate<int> eligible)
        {
            if (imageWidth < 1 || imageHeight < 1) throw new ArgumentOutOfRangeException(nameof(imageWidth));
            return SelectCore(faces, capturedAt, imageWidth, imageHeight, protectSpeakingTarget, eligible);
        }

        internal int SelectEnrolled(IReadOnlyList<MNNDetection> faces, double capturedAt, int width, int height,
            bool protectSpeakingTarget, IReadOnlyList<string> identities, HashSet<string> blocked)
        {
            bool preferEnrolled = false;
            for (int i = 0; i < faces.Count && !preferEnrolled; ++i)
                preferEnrolled = Usable(faces[i]) && identities[i] != null && !blocked.Contains(identities[i]);
            return Select(faces, capturedAt, width, height, protectSpeakingTarget, i => identities[i] == null
                ? !preferEnrolled : !blocked.Contains(identities[i]));
        }

        private int SelectCore(IReadOnlyList<MNNDetection> faces, double capturedAt, int width, int height,
            bool protectSpeakingTarget, Predicate<int> eligible = null)
        {
            if (faces == null) throw new ArgumentNullException(nameof(faces));
            MNNPresenceOptions.RequireTime(capturedAt, nameof(capturedAt));
            if (capturedAt < _lastTime) throw new ArgumentOutOfRangeException(nameof(capturedAt));
            _lastTime = capturedAt;
            bool continuing = _previous != null && capturedAt - _lastSeen <= _maximumGap;
            double largest = 1;
            if (width > 0)
                for (int i = 0; i < faces.Count; ++i)
                    if (Usable(faces[i]) && (eligible == null || eligible(i)))
                        largest = Math.Max(largest, (double)faces[i].Width * faces[i].Height);
            int index = -1;
            double best = 0, runnerUp = 0;
            for (int i = 0; i < faces.Count; ++i)
            {
                var face = faces[i];
                if (!Usable(face) || (eligible != null && !eligible(i))) continue;
                double score = continuing ? Continuity(_previous, face) : width > 0 ? Prominence(face, width, height, largest) : (double)face.Width * face.Height;
                if (score > best) { runnerUp = best; best = score; index = i; }
                else runnerUp = Math.Max(runnerUp, score);
            }
            if (continuing && best < .3)
            {
                Reset();
                return SelectCore(faces, capturedAt, width, height, false, eligible);
            }
            if (index < 0 || best - runnerUp <= best * .1)
            {
                if (index >= 0 || capturedAt - _lastSeen > _maximumGap) Reset();
                return -1;
            }
            if (protectSpeakingTarget) _challenger = null;
            if (continuing && width > 0 && !protectSpeakingTarget)
            {
                int challenger = -1;
                double strongest = Prominence(faces[index], width, height, largest), second = 0;
                for (int i = 0; i < faces.Count; ++i)
                {
                    if (i == index || !Usable(faces[i]) || (eligible != null && !eligible(i))) continue;
                    double rank = Prominence(faces[i], width, height, largest);
                    if (rank > strongest) { second = strongest; strongest = rank; challenger = i; }
                    else second = Math.Max(second, rank);
                }
                double current = Prominence(faces[index], width, height, largest);
                if (challenger >= 0 && strongest > current * 1.25 && strongest - second > strongest * .1)
                {
                    if (_challenger == null || IntersectionOverUnion(_challenger, faces[challenger]) < .4)
                        _challengerSince = capturedAt;
                    _challenger = faces[challenger];
                    if (capturedAt - _challengerSince >= .6)
                    { index = challenger; continuing = false; _challenger = null; }
                }
                else _challenger = null;
            }
            if (!continuing) TrackId = _session + ":" + (++_sequence);
            _previous = faces[index];
            _lastSeen = capturedAt;
            return index;
        }

        public void Reset() { _previous = _challenger = null; TrackId = null; }

        private static double Prominence(MNNDetection face, int width, int height, double largest)
        {
            double x = (face.X + face.Width * .5) / width * 2 - 1;
            double y = (face.Y + face.Height * .5) / height * 2 - 1;
            double center = 1 - Math.Min(1, Math.Sqrt(x * x + y * y));
            double size = Math.Sqrt((double)face.Width * face.Height / largest);
            return (.7 * size + .3 * center) * face.Score;
        }

        internal bool Usable(MNNDetection face) => face != null && face.Score >= _minimumScore && face.Score <= 1 &&
            face.Width > 0 && face.Height > 0 && !float.IsInfinity(face.Width) && !float.IsInfinity(face.Height) &&
            !float.IsNaN(face.X) && !float.IsNaN(face.Y) && !float.IsInfinity(face.X) && !float.IsInfinity(face.Y);

        private static double Continuity(MNNDetection previous, MNNDetection next)
        {
            double iou = IntersectionOverUnion(previous, next);
            double ratio = ((double)next.Width * next.Height) / ((double)previous.Width * previous.Height);
            if (ratio < .25 || ratio > 4) return iou;
            double x = next.X + next.Width * .5 - previous.X - previous.Width * .5;
            double y = next.Y + next.Height * .5 - previous.Y - previous.Height * .5;
            double distance = Math.Sqrt(x * x + y * y);
            double scale = Math.Min(previous.Width, next.Width);
            double near = Math.Max(0, 1 - distance / scale);
            // Scale changes around the same center should preserve one target. Ambiguous
            // candidates still pass through the same runner-up rejection above.
            return Math.Max(iou, near * .8);
        }

        private static double IntersectionOverUnion(MNNDetection a, MNNDetection b)
        {
            double width = Math.Max(0, Math.Min((double)a.X + a.Width, (double)b.X + b.Width) - Math.Max(a.X, b.X));
            double height = Math.Max(0, Math.Min((double)a.Y + a.Height, (double)b.Y + b.Height) - Math.Max(a.Y, b.Y));
            double intersection = width * height;
            return intersection / ((double)a.Width * a.Height + (double)b.Width * b.Height - intersection);
        }
    }
}
