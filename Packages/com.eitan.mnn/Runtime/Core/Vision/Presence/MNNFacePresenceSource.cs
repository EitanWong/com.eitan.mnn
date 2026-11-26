using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace MNN.Unity
{
    /// <summary>Owned convenience adapter for the existing SCRFD/MobileFaceNet task APIs.
    /// Other model families implement IMNNPresenceSource; the camera/controller never inspect model names.</summary>
    public sealed class MNNFacePresenceSource : IMNNVisualSpeechCaptureSource, IMNNVisualSpeechActivitySource, IDisposable
    {
        private readonly MNNImageTask _detector, _recognizer;
        private readonly MNNFacePresencePipeline _pipeline;
        public bool WantsTargetFaceFrames => _pipeline.WantsTargetFaceFrames;
        public bool CaptureTargetFace(MNNRgbImage image, double capturedAt) => _pipeline.CaptureTargetFace(image, capturedAt);
        public event Action<float[], double, string> TargetFaceCaptured
        {
            add { _pipeline.TargetFaceCaptured += value; }
            remove { _pipeline.TargetFaceCaptured -= value; }
        }

        public MNNVisualSpeechActivity Activity => _pipeline.Activity;

        private MNNFacePresenceSource(MNNImageTask detector, MNNImageTask recognizer, MNNFaceGallery gallery, HashSet<string> blocked)
        {
            _detector = detector; _recognizer = recognizer;
            _pipeline = new MNNFacePresencePipeline(detector, recognizer, gallery, null, blocked);
        }

        public static MNNFacePresenceSource Load(string detectorDirectory, string recognizerDirectory = null,
            MNNFaceGallery gallery = null, int threadCount = 4, MNNBackendType backend = MNNBackendType.Auto)
            => LoadCore(detectorDirectory, recognizerDirectory, gallery, null, threadCount, backend);

        /// <summary>In visual target-speaker mode, prefer recorded, allowed faces in the supplied gallery.
        /// A frame without a recognized, allowed face falls back to geometric tracking of unknown faces.</summary>
        public static MNNFacePresenceSource Load(string detectorDirectory, string recognizerDirectory,
            MNNFaceGallery gallery, MNNInteractionSettings settings)
        {
            var blocked = settings != null && settings.audioVisualSpeech && !settings.faceRecognition && recognizerDirectory != null
                ? new HashSet<string>((settings.identities ?? Array.Empty<MNNInteractionIdentity>())
                    .Where(person => !person.allowed && person.face.Length == 512).Select(person => person.id), StringComparer.Ordinal)
                : null;
            return LoadCore(detectorDirectory, recognizerDirectory, gallery, blocked, 4, MNNBackendType.Auto);
        }

        private static MNNFacePresenceSource LoadCore(string detectorDirectory, string recognizerDirectory,
            MNNFaceGallery gallery, HashSet<string> blocked, int threadCount, MNNBackendType backend)
        {
            var detector = MNNImageTask.Load(detectorDirectory, threadCount, backend);
            MNNImageTask recognizer = null;
            try
            {
                if (recognizerDirectory != null) recognizer = MNNImageTask.Load(recognizerDirectory, threadCount, backend);
                return new MNNFacePresenceSource(detector, recognizer, gallery, blocked);
            }
            catch { recognizer?.Dispose(); detector.Dispose(); throw; }
        }

        public MNNPresenceObservation Process(MNNRgbImage image, double capturedAt, CancellationToken cancellationToken = default) =>
            _pipeline.Process(image, capturedAt, cancellationToken);
        public void Reset() => _pipeline.Reset();
        public void Dispose() { _recognizer?.Dispose(); _detector.Dispose(); }
    }
}
