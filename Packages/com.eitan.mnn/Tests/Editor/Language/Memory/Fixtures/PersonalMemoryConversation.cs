using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MNN.Unity;

namespace MNN.Unity.Tests
{
    internal sealed class PersonalMemoryConversation : IDisposable
    {
        private sealed class Capture : IMNNAudioCaptureSource
        {
            public MNNPcmFormat CaptureFormat => new MNNPcmFormat(16000, 1);
            public int MaximumCaptureSamples => 512;
            public long DroppedCaptureBlocks => 0;
            public bool HasPendingCaptureFrames => false;
            public bool TryReadCapture(float[] samples, int offset, out MNNAudioFrameInfo info, out int count)
            { info = default; count = 0; return false; }
        }
        private sealed class Model : IMNNConversationTextProvider, IMNNConversationMemorySummaryProvider
        {
            internal readonly ManualResetEventSlim SummaryEntered = new ManualResetEventSlim();
            public async Task GenerateMemorySummaryAsync(IReadOnlyList<MNNOpenAIMessage> prompt, Func<string, Task> delta, CancellationToken token)
            { SummaryEntered.Set(); await Task.Delay(Timeout.Infinite, token); }
            internal readonly List<string> Prompts = new List<string>();
            public MNNRealtimeCapabilities Capabilities => new MNNRealtimeCapabilities(MNNRealtimeFeature.None, "memory fixture", null);
            public Task PrepareAsync(CancellationToken token) => Task.CompletedTask;
            public async Task GenerateAsync(IReadOnlyList<MNNOpenAIMessage> history, float[] audio, int rate, Func<string, Task> delta, CancellationToken token)
            {
                if (history[0].Text.StartsWith("Update cumulative", StringComparison.Ordinal))
                {
                    // Keep summaries pending so the actual runtime's recall must include durable turns.
                    throw new InvalidOperationException("Summary incorrectly used the foreground generation route.");
                }
                var prompt = new StringBuilder();
                foreach (var item in history) prompt.Append(item.Text).Append('\n');
                Prompts.Add(prompt.ToString());
                await delta("收到。");
            }
            public void Dispose() { }
        }
        private sealed class Context : IMNNConversationContext, IMNNConversationMemoryContext
        {
            private readonly MNNConversationPorts _ports;
            internal string Person;
            public IMNNConversationLongTermMemory LongTermMemory { get; }
            internal Context(MNNConversationPorts ports, MNNPersonalMemory memory) { _ports = ports; LongTermMemory = memory; }
            public string ResolveMemoryPerson(bool voice, float[] audio) => Person;
            public IMNNAudioCaptureSource Capture => _ports.Capture;
            public MNNRealtimeSession Session => _ports.Session;
            public IMNNConversationInput Input => _ports.InputState;
            public bool CanInterruptSpeech => false;
            public bool SpeakerAudible => false;
            public bool RequiresUtteranceSpeakerSelection => false;
            public bool AllowUnverifiedBargeIn => false;
            public TimeSpan MaximumCaptureAge => Timeout.InfiniteTimeSpan;
            public long CaptureRevision => 0;
            public int RealtimeInactivitySeconds { set { } }
            public Func<Task> FlushInputAsync { get; set; }
            public Func<long> LostInputFrames { get; set; }
            public Task InterruptAsync() => _ports.InterruptAsync();
            public IMNNRealtimeVoiceInputProcessor CreateVoiceInputProcessor(MNNPcmFormat format, int frames, IMNNRealtimeVoiceActivity activity) => _ports.CreateVoiceInputProcessor(format, frames, activity);
            public Task<float[]> PrepareVoiceAsync(float[] samples, CancellationToken token) => Task.FromResult(samples);
            public MNNConversationWakeHandoff TakeWakeCommand() => null;
            public void ResetIdentity() { }
            public bool RequestRealtimeExit(int revision) => false;
            public void PublishInputWarning(string text) { }
            public void PublishRecognitionPreview(int revision, string text) { }
            public bool TryPublishStage(MNNResponseId response, MNNConversationStage stage) => true;
            public bool TryPublishUserText(string text) => true;
            public bool TryPublishAssistantSnapshot(MNNResponseId response, StringBuilder text) => true;
            public Task<bool> PublishAssistantSnapshotAsync(MNNResponseId response, StringBuilder text, CancellationToken token) => Task.FromResult(true);
        }
        private readonly Context _context;
        private readonly Model _model;
        private readonly MNNConversationRuntime _runtime;
        private readonly MNNRealtimeSession _session;
        internal bool WaitForSummary() => _model.SummaryEntered.Wait(1000);
        internal IReadOnlyList<string> Prompts => _model.Prompts;
        internal PersonalMemoryConversation(MNNPersonalMemory memory)
        {
            var output = new MNNRealtimeOutputPipeline(new MNNPcmFormat(24000, 1), 512);
            MNNRealtimeSession session = null;
            var ports = new MNNConversationPorts(new Capture(), () => session);
            _context = new Context(ports, memory); _model = new Model();
            _runtime = new MNNConversationRuntime(_context, new MNNConversationOptions { speechOutput = false, endRealtimeOnExitIntent = false },
                output, MNNRealtimeRoute.TextChat, new MNNConversationProviders { Model = _model });
            session = new MNNRealtimeSession(_runtime, output); _session = session;
            session.StartAsync().GetAwaiter().GetResult();
        }
        internal void Send(string person, string text)
        {
            _context.Person = person;
            _runtime.SubmitTextAsync(text, CancellationToken.None).GetAwaiter().GetResult();
        }
        public void Dispose() => _session.StopAsync().GetAwaiter().GetResult();
    }
}
