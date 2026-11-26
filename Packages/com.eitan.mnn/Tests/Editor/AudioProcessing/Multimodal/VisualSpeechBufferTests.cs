using NUnit.Framework;

namespace MNN.Unity.Tests
{
    public sealed class VisualSpeechBufferTests
    {
        [Test]
        public void RealCaptureTimesAlignWithoutRestampingOldVideo()
        {
            var buffer = new MNNVisualSpeechBuffer();
            var crop = new float[112 * 112];
            for (int i = 0; i < 25; ++i) { crop[0] = i; buffer.Add(crop, 10 + i / 25.0, "target"); }
            var frames = buffer.Read(10, 16000, "target");
            Assert.That(frames.FrameCount, Is.EqualTo(25));
            Assert.That(frames.CopyFrames()[24 * 112 * 112], Is.EqualTo(24));
            Assert.That(buffer.Read(11, 16000, "target"), Is.Null);
            Assert.That(buffer.Read(10, 16000, "other"), Is.Null);
        }

        [Test]
        public void BriefInteriorCameraGapKeepsSameTrackConditioning()
        {
            var buffer = new MNNVisualSpeechBuffer();
            var crop = new float[112 * 112];
            for (int i = 0; i < 25; ++i)
                if (i < 10 || i > 12) buffer.Add(crop, 10 + i / 25.0, "target");
            Assert.That(buffer.Read(10, 16000, "target")?.FrameCount, Is.EqualTo(25));
            Assert.That(buffer.Read(9.8, 16000, "target"), Is.Null, "Do not fill missing leading evidence.");
        }

        [Test]
        public void GapsAndTargetReplacementInvalidateConditioning()
        {
            var buffer = new MNNVisualSpeechBuffer();
            var crop = new float[112 * 112];
            buffer.Add(crop, 1, "a"); buffer.Add(crop, 2, "a");
            Assert.That(buffer.Read(1, 16000, "a"), Is.Null);
            buffer.Add(crop, 2.04, "b");
            Assert.That(buffer.Read(2, 640, "a"), Is.Null);
            buffer.Clear();
            Assert.That(buffer.Read(2, 640, "b"), Is.Null);
        }
    }
}
