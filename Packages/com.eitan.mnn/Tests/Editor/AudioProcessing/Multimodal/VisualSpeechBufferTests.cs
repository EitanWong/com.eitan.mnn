using System;
using NUnit.Framework;

namespace MNN.Unity.Tests
{
    public sealed class VisualSpeechBufferTests
    {
        [Test]
        public void ShortReadDoesNotResampleAcrossALongInteriorGap()
        {
            var buffer = new MNNVisualSpeechBuffer();
            var crop = new float[112 * 112];
            buffer.Add(crop, 10, "target");
            buffer.Add(crop, 10.2, "target");

            Assert.That(buffer.Read(10, 640, "target"), Is.Not.Null, "A real frame is still usable.");
            Assert.That(buffer.Read(10, 1280, "target"), Is.Null, "Do not repeat a stale crop inside a long gap.");
            Assert.That(buffer.Read(9.98, 640, "target"), Is.Not.Null, "The short edge tolerance still applies.");
        }

        [Test]
        public void ReadAllocatesOnlyOnePixelPayloadAndExpiresWithoutOne()
        {
            var buffer = new MNNVisualSpeechBuffer(75);
            var crop = new float[112 * 112];
            for (int i = 0; i < 100; ++i) buffer.Add(crop, 10 + i / 25.0, "target");
            var warm = buffer.Read(11, 16000, "target");
            Assert.That(warm?.FrameCount, Is.EqualTo(25));
            Assert.That(buffer.Read(10, 16000, "target"), Is.Null);
            long before = GC.GetAllocatedBytesForCurrentThread();
            var probe = new byte[1024];
            long after = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(probe);
            if (after - before < 1024) Assert.Ignore("This runtime does not report thread allocations.");

            const int payloadBytes = 25 * 112 * 112 * sizeof(float);
            before = GC.GetAllocatedBytesForCurrentThread();
            var frames = buffer.Read(11, 16000, "target");
            long successBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            before = GC.GetAllocatedBytesForCurrentThread();
            var expired = buffer.Read(10, 16000, "target");
            long expiredBytes = GC.GetAllocatedBytesForCurrentThread() - before;
            TestContext.WriteLine($"Matched: {successBytes} B; expired: {expiredBytes} B");
            Assert.That(frames?.FrameCount, Is.EqualTo(25));
            Assert.That(expired, Is.Null);
            Assert.That(successBytes, Is.LessThanOrEqualTo(payloadBytes + 8192));
            Assert.That(expiredBytes, Is.LessThanOrEqualTo(8192));
        }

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
