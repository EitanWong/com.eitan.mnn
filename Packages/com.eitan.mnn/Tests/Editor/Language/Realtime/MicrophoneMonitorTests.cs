using System;
using System.Diagnostics;
using NUnit.Framework;

namespace MNN.Unity.Tests
{
    public sealed class MicrophoneMonitorTests
    {
        [Test]
        public void SilenceIsFreshInputAndNeverInventsAWaveform()
        {
            var monitor = new MNNMicrophoneMonitor();
            long now = Stopwatch.GetTimestamp();
            monitor.Publish(new float[320], 0, 320, 1, now);
            var points = new float[64];
            var state = monitor.Read(points, now);
            Assert.IsTrue(state.IsFresh);
            Assert.AreEqual(320, state.Frames);
            Assert.Zero(state.Rms);
            Assert.That(points, Is.All.EqualTo(0));
        }

        [Test]
        public void OppositePhaseStereoIsVisibleAndFramesAreNotSampleCount()
        {
            var monitor = new MNNMicrophoneMonitor();
            var pcm = new float[256];
            for (int i = 0; i < pcm.Length; i += 2) { pcm[i] = .5f; pcm[i + 1] = -.5f; }
            long now = Stopwatch.GetTimestamp();
            monitor.Publish(pcm, 0, pcm.Length, 2, now);
            var points = new float[64];
            var state = monitor.Read(points, now);
            Assert.AreEqual(128, state.Frames);
            Assert.AreEqual(.5f, state.Rms, 1e-6);
            Assert.That(points, Is.All.EqualTo(.5f));
        }

        [Test]
        public void StaleCallbacksClearWaveformAndResetDropsPriorSession()
        {
            var monitor = new MNNMicrophoneMonitor();
            var samples = new float[64];
            for (int i = 0; i < samples.Length; i++) samples[i] = .2f;
            long now = Stopwatch.GetTimestamp();
            monitor.Publish(samples, 0, samples.Length, 1, now);
            var points = new float[64];
            Assert.IsFalse(monitor.Read(points, now + 2 * Stopwatch.Frequency).IsFresh);
            Assert.That(points, Is.All.EqualTo(0));
            monitor.Reset();
            Assert.AreEqual(0, monitor.Read(points, now).Frames);
        }

        [Test]
        public void MonitorReadsDoNotConsumeOrReopenRecognitionCapture()
        {
            var port = new MNNRealtimeCapturePort(64);
            using (var producer = port.CreateProducer())
            {
                producer.Initialize(new MNNPcmFormat(16000, 1));
                producer.Submit(new float[160], new MNNPcmFormat(16000, 1));
                Assert.IsTrue(port.Microphone.Read(new float[64], Stopwatch.GetTimestamp()).IsFresh);
                Assert.IsFalse(port.Accepting);
                Assert.IsFalse(port.HasPendingCaptureFrames);
                port.Accepting = true;
                producer.Submit(new float[160], new MNNPcmFormat(16000, 1));
                port.Microphone.Read(new float[64], Stopwatch.GetTimestamp());
                Assert.IsTrue(port.TryReadCapture(new float[1920], 0, out _, out int count));
                Assert.AreEqual(160, count);
            }
        }

        [Test]
        public void InvalidSampleValuesNeverReachTheDisplay()
        {
            var monitor = new MNNMicrophoneMonitor();
            long now = Stopwatch.GetTimestamp();
            monitor.Publish(new[] { float.NaN, float.PositiveInfinity }, 0, 2, 1, now);
            var points = new float[64];
            var state = monitor.Read(points, now);
            Assert.Zero(state.Rms);
            Assert.Zero(state.Peak);
            Assert.That(points, Is.All.EqualTo(0));
        }
    }

    public sealed class MicrophoneFallbackTests
    {
        [Test]
        public void TriesPreferredThenEveryOtherDeviceWithoutRepeatingTheBrokenOne()
        {
            var fallback = new MNNMicrophoneFallback();
            var devices = new[] { "built-in", "headset", "usb" };
            Assert.AreEqual("headset", fallback.Select("headset", devices, 0));
            fallback.Failed("headset", 0);
            Assert.AreEqual("built-in", fallback.Select("headset", devices, 1));
            fallback.Failed("built-in", 1);
            Assert.AreEqual("usb", fallback.Select("headset", devices, 2));
            fallback.Failed("usb", 2);
            Assert.IsNull(fallback.Select("headset", devices, 3));
            Assert.AreEqual("headset", fallback.Select("headset", devices, 5));
        }

        [Test]
        public void KeepsLookingWhenAllInputsDisappearAndAcceptsNewlyConnectedInput()
        {
            var fallback = new MNNMicrophoneFallback();
            fallback.Failed("headset", 0);
            Assert.IsNull(fallback.Select("headset", Array.Empty<string>(), 1));
            Assert.IsNull(fallback.Select("headset", new[] { "headset" }, 2));
            Assert.AreEqual("new usb", fallback.Select("headset", new[] { "headset", "new usb" }, 3));
        }

        [Test]
        public void SlowModelRestartDoesNotKeepSelectingTheSameFailedPreferredInput()
        {
            var fallback = new MNNMicrophoneFallback();
            fallback.Failed("headset", 0);
            Assert.AreEqual("built-in", fallback.Select("headset", new[] { "headset", "built-in" }, 30));
        }
    }
}
