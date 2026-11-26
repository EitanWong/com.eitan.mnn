using System;

namespace MNN.Unity
{
    /// <summary>Real normalized target crops on the same capture clock as presence observations.</summary>
    public interface IMNNVisualSpeechSource : IMNNPresenceSource
    {
        event Action<float[], double, string> TargetFaceCaptured;
    }

    /// <summary>Single-owner lip-motion and head-facing evidence on the same clock as target crops.</summary>
    public interface IMNNVisualSpeechActivitySource : IMNNVisualSpeechSource
    {
        MNNVisualSpeechActivity Activity { get; }
    }

    /// <summary>Optional fast capture path. Crops the current image using fresh completed target geometry;
    /// may run concurrently with Process, without running detection or reading mutable model state.</summary>
    public interface IMNNVisualSpeechCaptureSource : IMNNVisualSpeechSource
    {
        bool WantsTargetFaceFrames { get; }
        bool CaptureTargetFace(MNNRgbImage image, double capturedAt);
    }
}
