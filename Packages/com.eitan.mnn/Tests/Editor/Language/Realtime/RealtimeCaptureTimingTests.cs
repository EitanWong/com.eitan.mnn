using System.Diagnostics;
using System;
using System.Threading;
using NUnit.Framework;

namespace MNN.Unity.Tests
{
    public sealed class RealtimeCaptureTimingTests
    {
        private sealed class Capture : IMNNAudioCaptureSource
        {
            internal long Ticks;
            internal int Available = 1;
            private int _read;
            public MNNPcmFormat CaptureFormat => new MNNPcmFormat(16000, 1);
            public int MaximumCaptureSamples => 512;
            public long DroppedCaptureBlocks => 0;
            public bool HasPendingCaptureFrames => Volatile.Read(ref _read) < Volatile.Read(ref Available);
            public bool TryReadCapture(float[] destination, int offset, out MNNAudioFrameInfo info, out int count)
            {
                info = default; count = 0;
                if (!HasPendingCaptureFrames) return false;
                int sequence = Interlocked.Increment(ref _read) - 1;
                Array.Fill(destination, .1f); count = 512;
                info = new MNNAudioFrameInfo(1, 1, sequence, sequence * 512, Ticks, CaptureFormat, sequence == 0);
                return true;
            }
        }
        private sealed class Vad : IMNNRealtimeVoiceActivity
        {
            private long _position;
            public MNNRealtimeVadUpdate ProcessFrame(float[] samples, int offset)
            { var result = new MNNRealtimeVadUpdate(_position, 1, true, false, false); _position += 512; return result; }
            public void Reset() => _position = 0;
        }

        [Test]
        public void CaptureWorkerCarriesSourceTimeRatherThanItsInferenceTime()
        {
            long captured = Stopwatch.GetTimestamp() - Stopwatch.Frequency;
            var source = new Capture { Ticks = captured };
            using (var queue = new MNNRealtimeModelInputBuffer(4, Timeout.InfiniteTimeSpan))
            using (var worker = new MNNRealtimeAudioCaptureWorker(source,
                new MNNRealtimeVoiceInputProcessor(source.CaptureFormat, new Vad(), 512), queue,
                maximumCaptureAge: Timeout.InfiniteTimeSpan))
            {
                worker.Start();
                Assert.That(SpinWait.SpinUntil(() => queue.HasPendingFrames, 1000), Is.True);
                Assert.That(worker.Stop(TimeSpan.FromSeconds(1)), Is.True);
                Assert.That(queue.TryRead(new float[512], 0, out var info), Is.True);
                Assert.That(info.CaptureStartedAtTicks, Is.EqualTo(captured));
                Assert.That(info.EnqueuedMonotonicTicks, Is.GreaterThan(captured));
            }
        }

        [Test]
        public void CaptureClockReanchorsAfterManualFlushEvenWithoutDeviceGap()
        {
            long first = Stopwatch.GetTimestamp() - Stopwatch.Frequency;
            var source = new Capture { Ticks = first };
            var pcm = new float[512];
            using var queue = new MNNRealtimeModelInputBuffer(4, Timeout.InfiniteTimeSpan);
            using var worker = new MNNRealtimeAudioCaptureWorker(source,
                new MNNRealtimeVoiceInputProcessor(source.CaptureFormat, new Vad(), 512), queue,
                maximumCaptureAge: Timeout.InfiniteTimeSpan);
            worker.Start();
            Assert.True(SpinWait.SpinUntil(() => queue.HasPendingFrames, 1000));
            Assert.True(queue.TryRead(pcm, 0, out _));
            Assert.True(worker.FlushAsync().Wait(1000));
            while (queue.TryRead(pcm, 0, out _)) { }
            long resumed = first + Stopwatch.Frequency / 2;
            source.Ticks = resumed;
            Volatile.Write(ref source.Available, 2);
            Assert.True(SpinWait.SpinUntil(() => queue.HasPendingFrames, 1000));
            Assert.True(queue.TryRead(pcm, 0, out var info));
            TestContext.WriteLine("resumed audio timestamp offset ms=" +
                (info.CaptureStartedAtTicks - resumed) * 1000.0 / Stopwatch.Frequency);
            Assert.That(info.CaptureStartedAtTicks, Is.EqualTo(resumed));
            Assert.True(info.Discontinuity);
        }

        [Test]
        public void CaptureTimestampSurvivesQueueingAndGapMarking()
        {
            using (var queue = new MNNRealtimeModelInputBuffer(1, Timeout.InfiniteTimeSpan))
            {
                long captured = Stopwatch.GetTimestamp() - Stopwatch.Frequency;
                var frame = new float[512];
                var vad = new MNNRealtimeVadUpdate(0, .9f, true, true, false);
                Assert.That(queue.TryWrite(frame, 0, vad, true, captured), Is.True);
                Assert.That(queue.TryRead(frame, 0, out var info), Is.True);
                Assert.That(info.CaptureStartedAtTicks, Is.EqualTo(captured));
                Assert.That(info.EnqueuedMonotonicTicks, Is.GreaterThan(captured));
                Assert.That(info.WithGap().CaptureStartedAtTicks, Is.EqualTo(captured));
            }
        }

        [Test]
        public void UtteranceTimeIncludesPrerollAndClearsAtAGap()
        {
            var utterance = new MNNRealtimeUtteranceBuffer();
            var frame = new float[512];
            long start = Stopwatch.Frequency * 10;
            for (int i = 0; i < 3; ++i) utterance.Append(frame, false, false, start + (long)(i * .032 * Stopwatch.Frequency));
            for (int i = 3; i < 9; ++i) utterance.Append(frame, true, false, start + (long)(i * .032 * Stopwatch.Frequency));
            Assert.That(utterance.CaptureStartedAtTicks, Is.EqualTo(start).Within(1));
            utterance.Append(frame, false, true, start + Stopwatch.Frequency);
            Assert.That(utterance.CaptureStartedAtTicks, Is.Zero);
        }
    }
}
