using System;
using NUnit.Framework;

namespace MNN.Unity.Tests
{
    public sealed class TrackedFaceCaptureTests
    {
        private static readonly MNNImagePoint[] Points = {
            new MNNImagePoint(38.2946f, 51.6963f), new MNNImagePoint(73.5318f, 51.5014f),
            new MNNImagePoint(56.0252f, 71.7366f), new MNNImagePoint(41.5493f, 92.3655f),
            new MNNImagePoint(70.7299f, 92.2041f)
        };

        [Test]
        public void FreshGeometryCropsTheCurrentFrameInsteadOfReplayingDetectionPixels()
        {
            var capture = new MNNTrackedFaceCapture();
            capture.Update(Points, "target", 1, 112, 112);
            var black = new MNNRgbImage(new byte[112 * 112 * 3], 112, 112);
            var pixels = new byte[112 * 112 * 3]; Array.Fill(pixels, (byte)255);
            var white = new MNNRgbImage(pixels, 112, 112);
            var a = capture.Capture(black, 1.02, out string track);
            var b = capture.Capture(white, 1.06, out _);
            Assert.That(track, Is.EqualTo("target"));
            Assert.That(a.Length, Is.EqualTo(112 * 112));
            Assert.That(b[56 * 112 + 56], Is.GreaterThan(a[56 * 112 + 56]));
        }

        [Test]
        public void CurrentPixelsCanBeCroppedBetweenSlowerDetectorUpdates()
        {
            var capture = new MNNTrackedFaceCapture();
            var image = new MNNRgbImage(new byte[112 * 112 * 3], 112, 112);
            capture.Update(Points, "target", 1, 112, 112);
            var crop = capture.Capture(image, 1.14, out var track);
            TestContext.WriteLine("detector age=140ms; crop=" + (crop != null));
            Assert.NotNull(crop, "A detector updating at 7–10 Hz must not leave gaps in the camera's 25 Hz conditioning stream.");
            Assert.AreEqual("target", track);
        }

        [Test]
        public void MissingStaleFutureOrDifferentSizeGeometryCannotSupplyConditioning()
        {
            var capture = new MNNTrackedFaceCapture();
            var image = new MNNRgbImage(new byte[112 * 112 * 3], 112, 112);
            Assert.That(capture.Capture(image, 1, out _), Is.Null);
            capture.Update(Points, "a", 1, 112, 112);
            Assert.That(capture.Capture(image, 1.251, out _), Is.Null);
            Assert.That(capture.Capture(image, .9, out _), Is.Null);
            Assert.That(capture.Capture(new MNNRgbImage(new byte[96 * 96 * 3], 96, 96), 1.02, out _), Is.Null);
            capture.Clear();
            Assert.That(capture.Capture(image, 1.02, out _), Is.Null);
            capture.Update(Points, "b", 1.03, 112, 112);
            Assert.That(capture.Capture(image, 1.04, out string track), Is.Not.Null);
            Assert.That(track, Is.EqualTo("b"));
        }
    }
}
