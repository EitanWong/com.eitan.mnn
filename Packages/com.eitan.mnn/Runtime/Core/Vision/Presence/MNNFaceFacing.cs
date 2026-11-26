using System;

namespace MNN.Unity
{
    /// <summary>Scale-normalized five-landmark head-facing proxy with a comfortable yaw region. Not eye gaze, calibrated depth or trained 3D pose.</summary>
    public static class MNNFaceFacing
    {
        internal static bool MouthInFrame(MNNImagePoint[] points, int width, int height)
        {
            if (points == null || points.Length != 5) return false;
            var left = points[3];
            var right = points[4];
            double dx = right.X - left.X, dy = right.Y - left.Y;
            double span = Math.Sqrt(dx * dx + dy * dy);
            // Require source pixels around both corners, not just a nonempty
            // aligned crop (which may contain padding or enlarged blur).
            double inset = Math.Max(1, .15 * span);
            bool Inside(MNNImagePoint point) => point.X >= inset && point.Y >= inset &&
                point.X < width - inset && point.Y < height - inset;
            return span >= 6 && Inside(left) && Inside(right);
        }

        public static float Estimate(MNNImagePoint[] points)
        {
            if (points == null || points.Length != 5) return 0;
            foreach (var point in points)
                if (float.IsNaN(point.X) || float.IsInfinity(point.X) || float.IsNaN(point.Y) || float.IsInfinity(point.Y)) return 0;
            double dx = points[1].X - points[0].X, dy = points[1].Y - points[0].Y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance < 1) return 0;
            double x = (points[0].X + points[1].X) * .5, y = (points[0].Y + points[1].Y) * .5;
            double nx = points[2].X - x, ny = points[2].Y - y;
            double mouthX = (points[3].X + points[4].X) * .5 - x, mouthY = (points[3].Y + points[4].Y) * .5 - y;
            double down = (-dy * mouthX + dx * mouthY) / distance;
            if (down < distance * .35) return 0;
            double yaw = Math.Abs(dx * nx + dy * ny) / (distance * distance);
            // Project onto the eye axis: nodding and in-plane roll do not imply
            // looking away. Keep a broad frontal plateau, then taper for clear yaw.
            return (float)Math.Max(0, Math.Min(1, (.55 - yaw) / .35));
        }
    }
}
