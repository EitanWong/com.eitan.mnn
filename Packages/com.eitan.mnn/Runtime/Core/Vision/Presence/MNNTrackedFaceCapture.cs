using System;
using System.Threading;

namespace MNN.Unity
{
    /// <summary>Immutable detector geometry shared with the independent camera crop path.</summary>
    internal sealed class MNNTrackedFaceCapture
    {
        // Detection runs asynchronously at a lower rate than the crop stream.
        private const double MaximumGeometryAge = .25;
        private Face _face;
        internal void Update(MNNImagePoint[] points, string track, double capturedAt, int width, int height) =>
            Volatile.Write(ref _face, points == null || track == null ? null :
                new Face((MNNImagePoint[])points.Clone(), track, capturedAt, width, height));

        internal float[] Capture(MNNRgbImage image, double capturedAt, out string track)
        {
            MNNPresenceOptions.RequireTime(capturedAt, nameof(capturedAt));
            var face = Volatile.Read(ref _face);
            track = null;
            if (face == null || capturedAt < face.Time || capturedAt - face.Time > MaximumGeometryAge ||
                image.Width != face.Width || image.Height != face.Height) return null;
            var crop = MNNImageTask.AlignFace(image, face.Points);
            // A refresh of the same track does not invalidate pixels already being cropped.
            if (!string.Equals(face.Track, Volatile.Read(ref _face)?.Track, StringComparison.Ordinal)) return null;
            track = face.Track;
            return MNNClearerVoiceFaceFrames.PrepareFrame(crop);
        }

        internal void Clear() => Volatile.Write(ref _face, null);
        private sealed class Face
        {
            internal readonly MNNImagePoint[] Points;
            internal readonly string Track;
            internal readonly double Time;
            internal readonly int Width, Height;
            internal Face(MNNImagePoint[] points, string track, double time, int width, int height)
            { Points = points; Track = track; Time = time; Width = width; Height = height; }
        }
    }
}
