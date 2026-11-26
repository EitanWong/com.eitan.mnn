using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace MNN.Unity.Tests
{
    public sealed class ConversationEndpointTests
    {
        private sealed class Capture : IMNNAudioCaptureSource
        {
            public MNNPcmFormat CaptureFormat => new MNNPcmFormat(16000, 1);
            public int MaximumCaptureSamples => 512;
            public long DroppedCaptureBlocks => 0;
            public bool HasPendingCaptureFrames => false;
            public bool TryReadCapture(float[] buffer, int offset, out MNNAudioFrameInfo info, out int count)
            { info = default; count = 0; return false; }
        }
        private sealed class Turn : IMNNConversationTurnProvider
        {
            public int Calls, Samples;
            public bool Complete;
            public MNNRealtimeCapabilities Capabilities => null;
            public Task PrepareAsync(CancellationToken token) => Task.CompletedTask;
            public Task<bool> IsTurnCompleteAsync(float[] audio, int rate, CancellationToken token)
            { ++Calls; Samples = audio.Length; return Task.FromResult(Complete); }
            public void Dispose() { }
        }
        private sealed class Runtime : MNNConversationRuntime
        {
            internal Runtime(Turn turn, bool filter = false) : base(new MNNConversationPorts(new Capture(), () => null),
                new MNNConversationOptions { speechOutput = false, filterVoiceInput = filter },
                new MNNRealtimeOutputPipeline(new MNNPcmFormat(24000, 1), 512),
                MNNRealtimeRoute.CascadedSpeech, new MNNConversationProviders { Turn = turn }) { }
            internal void Append(bool speech, int frames)
            {
                var frame = new float[512];
                if (speech) for (int i = 0; i < frame.Length; ++i) frame[i] = (float)(.1 * Math.Sin(i * .1));
                for (int i = 0; i < frames; ++i) _utterance.Append(frame, speech);
            }
            internal bool Evaluate()
            {
                if (ShouldEvaluateTurn())
                {
                    BeginTurnCandidate();
                    _turnTask.GetAwaiter().GetResult();
                    FinishTurnCandidate();
                }
                return _acceptedAudio != null;
            }
        }
        private sealed class SlowTurn : IMNNConversationTurnProvider
        {
            public readonly TaskCompletionSource<bool> Entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly TaskCompletionSource<bool> Release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public MNNRealtimeCapabilities Capabilities => null;
            public Task PrepareAsync(CancellationToken token) => Task.CompletedTask;
            public async Task<bool> IsTurnCompleteAsync(float[] audio, int rate, CancellationToken token)
            {
                Entered.TrySetResult(true);
                using (token.Register(() => Release.TrySetCanceled())) await Release.Task.ConfigureAwait(false);
                return false;
            }
            public void Dispose() { }
        }
        private sealed class Reply : IMNNConversationTextProvider, IMNNConversationAsrProvider
        {
            public int Calls;
            public MNNRealtimeCapabilities Capabilities => null;
            public Task PrepareAsync(CancellationToken token) => Task.CompletedTask;
            public Task<string> TranscribeAsync(float[] audio, int rate, CancellationToken token) => Task.FromResult("请告诉我今天的天气");
            public Task GenerateAsync(IReadOnlyList<MNNOpenAIMessage> history, float[] audio, int rate, Func<string, Task> delta, CancellationToken token)
            { Interlocked.Increment(ref Calls); return delta("收到请求。"); }
            public void Dispose() { }
        }
        private sealed class ListeningRuntime : MNNConversationRuntime
        {
            private long _sample;
            internal ListeningRuntime(MNNConversationPorts ports, MNNRealtimeOutputPipeline output, SlowTurn turn, Reply reply)
                : base(ports, new MNNConversationOptions { speechOutput = false, endRealtimeOnExitIntent = false, maximumUtteranceSeconds = 2 },
                    output, MNNRealtimeRoute.CascadedSpeech, new MNNConversationProviders { Model = reply, Asr = reply, Turn = turn }) { }
            internal void Feed(bool speech, int count)
            {
                var frame = new float[512];
                if (speech) for (int i = 0; i < frame.Length; ++i) frame[i] = (float)(.1 * Math.Sin(i * .1));
                for (int i = 0; i < count; ++i)
                {
                    var wait = Stopwatch.StartNew();
                    while (_input.HasPendingFrames && wait.ElapsedMilliseconds < 1000) Thread.Sleep(1);
                    Assert.True(_input.TryWrite(frame, 0, new MNNRealtimeVadUpdate(_sample, speech ? 1 : 0, speech, false, false)));
                    _sample += 512;
                }
            }
        }
        [Test]
        public void RealtimeLoopSendsExactlyOnceWhenEndpointWorkOutlivesCaptureCapacity()
        {
            var turn = new SlowTurn(); var reply = new Reply();
            MNNRealtimeSession session = null;
            var output = new MNNRealtimeOutputPipeline(new MNNPcmFormat(24000, 1), 512);
            var ports = new MNNConversationPorts(new Capture(), () => session) { MaximumCaptureAge = Timeout.InfiniteTimeSpan };
            var runtime = new ListeningRuntime(ports, output, turn, reply);
            session = new MNNRealtimeSession(runtime, output);
            try
            {
                session.StartAsync().GetAwaiter().GetResult(); ports.SetRealtime(true);
                runtime.Feed(true, 10); runtime.Feed(false, 18);
                Assert.True(turn.Entered.Task.Wait(1000), "Semantic endpoint should start on the first pause.");
                runtime.Feed(false, 90);
                turn.Release.TrySetResult(true);
                runtime.Feed(false, 10);
                var wait = Stopwatch.StartNew();
                while (Volatile.Read(ref reply.Calls) == 0 && wait.ElapsedMilliseconds < 1500) Thread.Sleep(1);
                TestContext.WriteLine("realtime requests=" + reply.Calls + "; endpoint silence > 2s capture capacity");
                Assert.AreEqual(1, reply.Calls, "The real input loop must send the completed sentence once after slow endpoint work.");
            }
            finally { session.StopAsync().GetAwaiter().GetResult(); }
        }

        [Test]
        public void LongValidationSilenceDoesNotDiscardOrGrowTheUtterance()
        {
            var runtime = new Runtime(new Turn());
            runtime.Append(true, 10);
            runtime.Append(false, 1200);
            Assert.True(runtime.Evaluate(), "A delayed worker must still submit the whole sentence after silence reaches capacity.");
            TestContext.WriteLine("10 speech frames + 1200 silent frames: accepted=True");
        }
        [Test]
        public void NegativeModelCannotHoldACompletedUtteranceUntilRecordingCapacity()
        {
            var turn = new Turn(); var runtime = new Runtime(turn);
            runtime.Append(true, 10); runtime.Append(false, 18);
            Assert.False(runtime.Evaluate(), "A short pause still respects the semantic detector.");
            runtime.Append(false, 45);
            bool accepted = runtime.Evaluate();
            TestContext.WriteLine("silence_ms=2016; accepted=" + accepted + "; detector_calls=" + turn.Calls);
            Assert.True(accepted, "Continuous silence must eventually submit without waiting 30 seconds.");
        }
        [Test]
        public void PositiveModelSubmitsAtFirstCandidateWithoutWaitingForFallback()
        {
            var turn = new Turn { Complete = true }; var runtime = new Runtime(turn);
            runtime.Append(true, 10); runtime.Append(false, 18);
            Assert.True(runtime.Evaluate()); Assert.AreEqual(1, turn.Calls);
        }
        [Test]
        public void RetryPreservesSpeechInsteadOfFeedingAnEverGrowingSilentTail()
        {
            var turn = new Turn(); var runtime = new Runtime(turn);
            runtime.Append(true, 10); runtime.Append(false, 18); runtime.Evaluate();
            int first = turn.Samples;
            runtime.Append(false, 17); runtime.Evaluate();
            TestContext.WriteLine("first_samples=" + first + "; retry_samples=" + turn.Samples);
            Assert.LessOrEqual(turn.Samples, 10 * 512 + 800 * 16);
            Assert.AreEqual(2, turn.Calls);
        }
        [Test]
        public void ResumedSpeechRestartsTheSilenceBudget()
        {
            var runtime = new Runtime(new Turn());
            runtime.Append(true, 10); runtime.Append(false, 55); runtime.Evaluate();
            runtime.Append(true, 2); runtime.Append(false, 18);
            Assert.False(runtime.Evaluate(), "Previous silence cannot force completion after speech resumes.");
        }
        [Test]
        public void SilenceFallbackStillRejectsVoiceWithoutRequiredValidation()
        {
            var runtime = new Runtime(new Turn(), filter: true);
            runtime.Append(true, 10); runtime.Append(false, 63);
            Assert.False(runtime.Evaluate());
            Assert.AreEqual("No speech recognition provider for voice validation", runtime.LastVoiceRejection);
        }
    }
}
