using System.Collections.Generic;
using NUnit.Framework;

namespace MNN.Unity.Tests
{
    public sealed class FaceTargetTrackerTests
    {
        private static MNNDetection Box(float x, float size = 100) => new MNNDetection(0, "face", .9f, x, 0, size, size);

        [Test]
        public void EnrolledFacesTakePriorityThenFallBackToTheVisibleGuest()
        {
            var tracker = new MNNFaceTargetTracker();
            var blocked = new HashSet<string>();
            var guest = new MNNDetection(0, "face", .9f, 210, 130, 220, 220);
            var faces = new[] { guest, Box(10, 50), Box(95, 115) };
            Assert.AreEqual(0, tracker.SelectEnrolled(new[] { guest }, 0, 640, 480, false, new string[1], blocked));
            var guestTrack = tracker.TrackId;

            Assert.AreEqual(2, tracker.SelectEnrolled(faces, .1, 640, 480, true, new[] { null, "small", "large" }, blocked));
            var enrolledTrack = tracker.TrackId;
            Assert.AreNotEqual(guestTrack, enrolledTrack);
            Assert.AreEqual(2, tracker.SelectEnrolled(faces, .2, 640, 480, false, new[] { null, "small", "large" }, blocked));
            Assert.AreEqual(enrolledTrack, tracker.TrackId);

            Assert.AreEqual(0, tracker.SelectEnrolled(new[] { guest }, .3, 640, 480, false, new string[1], blocked));
            Assert.AreNotEqual(enrolledTrack, tracker.TrackId);
        }

        [Test]
        public void BlockedAndLowConfidenceFacesCannotBecomeTargets()
        {
            var tracker = new MNNFaceTargetTracker();
            var blocked = new HashSet<string> { "blocked" };
            var lowConfidence = new MNNDetection(0, "face", .4f, 270, 190, 140, 140);
            var faces = new[] { Box(175, 300), Box(10), lowConfidence };
            Assert.AreEqual(1, tracker.SelectEnrolled(faces, 0, 640, 480, false, new[] { "blocked", null, "recorded" }, blocked));
            Assert.AreEqual(-1, tracker.SelectEnrolled(new[] { faces[0] }, .1, 640, 480, false, new[] { "blocked" }, blocked));
        }

        [Test]
        public void VisualTargetModeNeedsFaceMatchingOnlyWhenFacesAreRecorded()
        {
            var settings = new MNNInteractionSettings { visualPresence = true, audioVisualSpeech = true, recognizePeople = false };
            Assert.IsFalse(settings.UsesFaceIdentity);
            settings.identities = new[] { new MNNInteractionIdentity { face = new float[512] } };
            Assert.IsTrue(settings.UsesFaceIdentity);
            settings.audioVisualSpeech = false;
            Assert.IsFalse(settings.UsesFaceIdentity);
        }

        [Test]
        public void LargerNewcomerCannotStealAnExistingTarget()
        {
            var tracker = new MNNFaceTargetTracker();
            Assert.That(tracker.Select(new[] { Box(0) }, 0), Is.EqualTo(0));
            string track = tracker.TrackId;
            Assert.That(tracker.Select(new[] { Box(300, 200), Box(2) }, .1), Is.EqualTo(1));
            Assert.That(tracker.TrackId, Is.EqualTo(track));
            tracker.Select(new[] { Box(300, 200) }, .2);
            Assert.That(tracker.TrackId, Is.Not.EqualTo(track));
        }

        [Test]
        public void SimilarCrossingFacesInvalidateContinuityAndMissingFramesExpire()
        {
            var tracker = new MNNFaceTargetTracker();
            tracker.Select(new[] { Box(0) }, 0);
            string track = tracker.TrackId;
            Assert.That(tracker.Select(new[] { Box(1), Box(2) }, .1), Is.EqualTo(-1));
            Assert.That(tracker.TrackId, Is.Null);
            tracker.Select(new[] { Box(0) }, .2);
            Assert.That(tracker.TrackId, Is.Not.EqualTo(track));
            track = tracker.TrackId;
            Assert.That(tracker.Select(new MNNDetection[0], .3), Is.EqualTo(-1));
            tracker.Select(new[] { Box(0) }, 2);
            Assert.That(tracker.TrackId, Is.Not.EqualTo(track));
        }

        [Test]
        public void CenterBreaksAnEqualSizeTieAndClearSizeDominatesDistanceProxy()
        {
            var tracker = new MNNFaceTargetTracker();
            var center = new MNNDetection(0, "face", .9f, 270, 190, 100, 100);
            var edge = new MNNDetection(0, "face", .9f, 10, 190, 100, 100);
            Assert.AreEqual(1, tracker.Select(new[] { edge, center }, 0, 640, 480));
            tracker.Reset();
            var nearby = new MNNDetection(0, "face", .9f, 20, 100, 220, 220);
            Assert.AreEqual(0, tracker.Select(new[] { nearby, center }, 1, 640, 480));
        }

        [Test]
        public void AStrongerTargetNeedsSustainedEvidenceBeforeAutomaticHandover()
        {
            var tracker = new MNNFaceTargetTracker();
            var edge = new MNNDetection(0, "face", .9f, 10, 190, 80, 80);
            var center = new MNNDetection(0, "face", .9f, 240, 160, 160, 160);
            tracker.Select(new[] { edge }, 0, 640, 480); string track = tracker.TrackId;
            Assert.AreEqual(0, tracker.Select(new[] { edge, center }, .1, 640, 480));
            Assert.AreEqual(track, tracker.TrackId);
            Assert.AreEqual(0, tracker.Select(new[] { edge, center }, .4, 640, 480));
            Assert.AreEqual(1, tracker.Select(new[] { edge, center }, .8, 640, 480));
            Assert.AreNotEqual(track, tracker.TrackId);
        }

        [Test]
        public void ActiveSpeakerRetainsFocusEvenWhenALargerPersonStaysNearby()
        {
            var tracker = new MNNFaceTargetTracker();
            var current = new MNNDetection(0, "face", .9f, 10, 190, 80, 80);
            var newcomer = new MNNDetection(0, "face", .9f, 240, 160, 160, 160);
            tracker.Select(new[] { current }, 0, 640, 480);
            string track = tracker.TrackId;
            for (int i = 1; i <= 20; ++i)
                Assert.AreEqual(0, tracker.Select(new[] { current, newcomer }, i * .1, 640, 480, true));
            Assert.AreEqual(track, tracker.TrackId);
            Assert.AreEqual(0, tracker.Select(new[] { current, newcomer }, 2.1, 640, 480, false));
            Assert.AreEqual(1, tracker.Select(new[] { current, newcomer }, 2.71, 640, 480, false));
        }
    }
}
