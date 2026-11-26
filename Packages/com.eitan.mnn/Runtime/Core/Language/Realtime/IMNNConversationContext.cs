using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MNN.Unity
{
    /// <summary>Optional synchronized speech input. Unknown capture time is never replaced with recognition time.</summary>
    public interface IMNNTimedConversationVoiceInput
    {
        Task<float[]> PrepareVoiceAsync(float[] samples, long captureStartedAtTicks, CancellationToken token);
    }

    /// <summary>Optional visual speech admission for automatic input; explicit recordings bypass this gate.
    /// Unknown capture time must not be replaced by processing time.</summary>
    public interface IMNNConversationVisualSpeechGate
    {
        bool AllowsRealtimeSpeech(long captureStartedAtTicks);
    }

    /// <summary>Optional target-aware admission for conversations with synchronized camera evidence.</summary>
    public interface IMNNConversationVisualSpeechTrack
    {
        bool UsesVisualSpeechTrack { get; }
        string GetVisualSpeechTrack(long captureStartedAtTicks, string activeTrack, out bool speaking);
        Task<float[]> PrepareVisualVoiceAsync(float[] samples, long captureStartedAtTicks, string track, CancellationToken token);
    }

    public interface IMNNConversationContext
    {
        IMNNAudioCaptureSource Capture { get; }
        MNNRealtimeSession Session { get; }
        IMNNConversationInput Input { get; }
        bool CanInterruptSpeech { get; }
        bool SpeakerAudible { get; }
        bool RequiresUtteranceSpeakerSelection { get; }
        bool AllowUnverifiedBargeIn { get; }
        TimeSpan MaximumCaptureAge { get; }
        long CaptureRevision { get; }
        int RealtimeInactivitySeconds { set; }
        Func<Task> FlushInputAsync { get; set; }
        Func<long> LostInputFrames { get; set; }
        Task InterruptAsync();
        IMNNRealtimeVoiceInputProcessor CreateVoiceInputProcessor(MNNPcmFormat format, int maximumBlockFrames, IMNNRealtimeVoiceActivity activity);
        Task<float[]> PrepareVoiceAsync(float[] samples, CancellationToken token);
        MNNConversationWakeHandoff TakeWakeCommand();
        void ResetIdentity();
        bool RequestRealtimeExit(int revision);
        void PublishInputWarning(string message);
        void PublishRecognitionPreview(int revision, string text);
        bool TryPublishStage(MNNResponseId response, MNNConversationStage stage);
        bool TryPublishUserText(string text);
        bool TryPublishAssistantSnapshot(MNNResponseId response, StringBuilder text);
        Task<bool> PublishAssistantSnapshotAsync(MNNResponseId response, StringBuilder text, CancellationToken token);
    }
}
