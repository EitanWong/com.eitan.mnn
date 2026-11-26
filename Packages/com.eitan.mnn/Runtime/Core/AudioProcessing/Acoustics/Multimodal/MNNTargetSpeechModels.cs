using System;
using System.Collections.Generic;
using System.Threading;

namespace MNN.Unity
{
    /// <summary>Owns existing model APIs for one target session. Adds no native code or ABI.</summary>
    internal sealed class MNNTargetSpeechModels : IMNNTargetSpeechModels
    {
        private MNNAvConvTasNetExtraction _visual;
        private MNNSpExPlusExtraction _reference;
        private MNNSpExPlusReference _conditioning;
        private MNNSpeechSeparator _separation;
        private IMNNAcousticSpeakerEncoder _speaker;

        internal static MNNTargetSpeechModels Load(string root, MNNInteractionSettings settings, MNNAcousticSettings acoustics, CancellationToken token)
        {
            settings.Validate(); acoustics.Validate();
            foreach (var identity in settings.identities)
                if (identity.voice.Length > 0 && settings.UsesVoiceIdentity && identity.voiceModel != acoustics.speakerDirectory)
                    throw new InvalidOperationException("The speaker model changed. Update the saved voice recordings before using identity restrictions.");
            var models = new MNNTargetSpeechModels();
            try
            {
                var factory = new MNNAcousticMnnModelFactory();
                token.ThrowIfCancellationRequested();
                if (settings.audioVisualSpeech) models._visual = MNNAvConvTasNetExtraction.Load(
                    MNNAcousticModelResources.ResolvePath(root, settings.audioVisualDirectory), settings.targetThreadCount);
                token.ThrowIfCancellationRequested();
                if (settings.referenceSpeaker) models._reference = MNNSpExPlusExtraction.Load(
                    MNNAcousticModelResources.ResolvePath(root, settings.referenceSpeakerDirectory), settings.targetThreadCount);
                token.ThrowIfCancellationRequested();
                if (settings.separateSpeakers || !settings.audioVisualSpeech) models._separation = MNNSpeechSeparator.Load(
                    MNNAcousticModelResources.ResolvePath(root, acoustics.separationDirectory), settings.targetThreadCount, MNNBackendType.Auto);
                token.ThrowIfCancellationRequested();
                models._speaker = factory.CreateSpeaker(MNNAcousticModelResources.ResolvePath(root, acoustics.speakerDirectory));
                token.ThrowIfCancellationRequested();
                return models;
            }
            catch (Exception failure)
            {
                try { models.Dispose(); }
                catch (Exception cleanup) { throw new AggregateException("Target speech loading and cleanup failed.", failure, cleanup); }
                throw;
            }
        }

        public float[] ExtractVisual(float[] audio, MNNVisualSpeechFrames frames, CancellationToken token) =>
            _visual.Extract(audio, frames.CopyFrames(), frames.FrameCount, 16000, token);
        public void EnrollReference(float[] target, CancellationToken token) => _conditioning = _reference.EncodeReference(target, 16000, token);
        public float[] ExtractReference(float[] audio, CancellationToken token) => _reference.Extract(audio, _conditioning, 16000, token);
        public float[][] Separate(float[] audio, CancellationToken token)
        {
            var result = _separation.Separate(audio, 16000, token);
            return new[] { result.Speaker0, result.Speaker1 };
        }
        public float[] Encode(float[] audio, CancellationToken token) => _speaker.Encode(audio, token);
        public void Dispose()
        {
            List<Exception> errors = null;
            MNNAcousticModelResources.Release(ref _visual, ref errors);
            MNNAcousticModelResources.Release(ref _reference, ref errors);
            MNNAcousticModelResources.Release(ref _separation, ref errors);
            MNNAcousticModelResources.Release(ref _speaker, ref errors);
            MNNAcousticModelResources.ThrowIfFailed(errors);
        }
    }
}
