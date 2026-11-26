using System;
using System.Threading;

namespace MNN.Unity
{
    /// <summary>One worker's loaded target models. Enrollment consumes isolated target speech, never a mixture.</summary>
    public interface IMNNTargetSpeechModels : IDisposable
    {
        float[] ExtractVisual(float[] audio, MNNVisualSpeechFrames frames, CancellationToken token);
        void EnrollReference(float[] target, CancellationToken token);
        float[] ExtractReference(float[] audio, CancellationToken token);
        float[][] Separate(float[] audio, CancellationToken token);
        float[] Encode(float[] audio, CancellationToken token);
    }
}
