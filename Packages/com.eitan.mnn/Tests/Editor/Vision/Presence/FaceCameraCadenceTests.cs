using NUnit.Framework;

namespace MNN.Unity.Tests
{
    public sealed class FaceCameraCadenceTests
    {
        [Test]
        public void ThirtyFpsCameraCanSupplyTwentyFiveFpsAnalysisWithoutRoundingEveryIntervalUp()
        {
            double deadline = 1;
            int captures = 0;
            for (int frame = 0; frame < 300; ++frame)
            {
                double now = 1 + frame / 30.0;
                if (now < deadline) continue;
                ++captures;
                deadline = MNNFaceCameraComponent.NextCaptureTime(deadline, now, 25);
            }
            Assert.That(captures, Is.InRange(249, 251));
        }

        [Test]
        public void MissedDeadlinesDoNotQueueOldCameraFrames()
        {
            double next = MNNFaceCameraComponent.NextCaptureTime(1, 10, 25);
            Assert.That(next, Is.InRange(10, 10.04));
        }
    }
}
