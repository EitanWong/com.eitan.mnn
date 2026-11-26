using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace MNN.Unity
{
    /// <summary>Worker-owned SCRFD -> stable target -> five-point alignment -> optional MobileFaceNet/gallery.
    /// Caller owns the supplied models. A missing/ambiguous face produces an absent observation.
    /// Capture and UI clocks must agree. Pass the result to MNNPresenceController or MNNPresenceComponent.</summary>
    public sealed class MNNFacePresencePipeline : IMNNVisualSpeechCaptureSource, IMNNVisualSpeechActivitySource
    {
        private readonly MNNImageTask _detector, _recognizer;
        private readonly MNNFaceGallery _gallery;
        private readonly MNNFaceTargetTracker _tracker;
        private readonly HashSet<string> _blocked;
        private readonly MNNTrackedFaceCapture _capture = new MNNTrackedFaceCapture();
        private int _cameraCapture;
        public event Action<float[], double, string> TargetFaceCaptured;
        public MNNVisualSpeechActivity Activity { get; } = new MNNVisualSpeechActivity();
        public bool WantsTargetFaceFrames => TargetFaceCaptured != null;

        public bool CaptureTargetFace(MNNRgbImage image, double capturedAt)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));
            var listener = TargetFaceCaptured;
            if (listener == null) return false;
            Interlocked.Exchange(ref _cameraCapture, 1);
            var frame = _capture.Capture(image, capturedAt, out string track);
            if (frame == null) return false;
            Activity.Observe(frame, capturedAt, track);
            listener(frame, capturedAt, track);
            return true;
        }

        public MNNFacePresencePipeline(MNNImageTask detector, MNNImageTask recognizer = null,
            MNNFaceGallery gallery = null, MNNFaceTargetTracker tracker = null)
            : this(detector, recognizer, gallery, tracker, null) { }

        internal MNNFacePresencePipeline(MNNImageTask detector, MNNImageTask recognizer,
            MNNFaceGallery gallery, MNNFaceTargetTracker tracker, HashSet<string> blocked)
        {
            if (detector == null) throw new ArgumentNullException(nameof(detector));
            if (detector.Profile != MNNImageTaskProfile.Scrfd500M) throw new ArgumentException("Expected SCRFD face detection.", nameof(detector));
            if ((recognizer == null) != (gallery == null) || recognizer != null && recognizer.Profile != MNNImageTaskProfile.MobileFaceNet)
                throw new ArgumentException("Recognition requires MobileFaceNet and an enrolled gallery together.", nameof(recognizer));
            _detector = detector; _recognizer = recognizer; _gallery = gallery;
            _tracker = tracker ?? new MNNFaceTargetTracker();
            _blocked = blocked;
        }

        public MNNPresenceObservation Process(MNNRgbImage image, double capturedAt, CancellationToken cancellationToken = default)
        {
            MNNPresenceOptions.RequireTime(capturedAt, nameof(capturedAt));
            var result = _detector.Process(image, cancellationToken);
            if (result.Detections == null) throw new InvalidDataException("Face detector returned no detection list.");
            bool speaking = Activity.GetState(capturedAt) == MNNVisualSpeechActivityState.Speaking;
            var identities = _blocked != null && result.Detections.Length > 0
                ? RecognizeCandidates(image, result, cancellationToken) : null;
            int selected = identities == null
                ? _tracker.Select(result.Detections, capturedAt, image.Width, image.Height, speaking)
                : _tracker.SelectEnrolled(result.Detections, capturedAt, image.Width, image.Height, speaking, identities, _blocked);
            var geometry = new MNNPresenceDetectionFrame(image.Width, image.Height, result.Detections, selected);
            if (selected < 0) { _capture.Clear(); Activity.Clear(); return MNNPresenceObservation.Absent(capturedAt, geometry); }
            var listener = TargetFaceCaptured;
            // The fast camera path publishes each current image once. Detection only refreshes geometry.
            var captureFace = Volatile.Read(ref _cameraCapture) == 0 ? listener : null;
            MNNRgbImage crop = null;
            if (_recognizer != null || listener != null)
            {
                RequireLandmarks(result);
                var landmarks = result.FaceKeypoints[selected];
                Activity.ObserveFacing(MNNFaceFacing.Estimate(landmarks), capturedAt, _tracker.TrackId,
                    MNNFaceFacing.MouthInFrame(landmarks, image.Width, image.Height));
                _capture.Update(result.FaceKeypoints[selected], _tracker.TrackId, capturedAt, image.Width, image.Height);
                if ((_recognizer != null && identities == null) || captureFace != null)
                    crop = MNNImageTask.AlignFace(image, result.FaceKeypoints[selected]);
            }
            string identity = identities != null ? identities[selected] : crop != null && _recognizer != null
                ? _gallery.Recognize(_recognizer.Process(crop, cancellationToken).Vector) : null;
            cancellationToken.ThrowIfCancellationRequested();
            if (captureFace != null)
            {
                var normalized = MNNClearerVoiceFaceFrames.PrepareFrame(crop);
                Activity.Observe(normalized, capturedAt, _tracker.TrackId);
                captureFace(normalized, capturedAt, _tracker.TrackId);
            }
            return new MNNPresenceObservation(capturedAt, MNNPresenceKind.Face, _tracker.TrackId,
                result.Detections[selected].Score, identity, geometry);
        }

        private string[] RecognizeCandidates(MNNRgbImage image, MNNImageTaskResult result, CancellationToken cancellationToken)
        {
            RequireLandmarks(result);
            var identities = new string[result.Detections.Length];
            for (int i = 0; i < identities.Length; ++i)
            {
                if (!_tracker.Usable(result.Detections[i])) continue;
                cancellationToken.ThrowIfCancellationRequested();
                var crop = MNNImageTask.AlignFace(image, result.FaceKeypoints[i]);
                identities[i] = _gallery.Recognize(_recognizer.Process(crop, cancellationToken).Vector);
            }
            return identities;
        }

        private static void RequireLandmarks(MNNImageTaskResult result)
        {
            if (result.FaceKeypoints == null || result.FaceKeypoints.Length != result.Detections.Length)
                throw new InvalidDataException("Target conditioning requires SCRFD five-point landmarks.");
        }

        public void Reset() { Activity.Clear(); _capture.Clear(); Interlocked.Exchange(ref _cameraCapture, 0); _tracker.Reset(); }
    }
}
