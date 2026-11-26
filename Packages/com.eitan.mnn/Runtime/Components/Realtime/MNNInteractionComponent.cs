using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace MNN.Unity
{
    /// <summary>Shared capability owner. Applications inject models/capture and supply presentation groups;
    /// no application-specific state machine, UI, microphone transport or model-name routing is required.</summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MNNPresenceComponent), typeof(MNNFaceCameraComponent))]
    [AddComponentMenu("MNN/Realtime/Multimodal Interaction")]
    public sealed class MNNInteractionComponent : MonoBehaviour
    {
        private MNNInteractionSettings _settings = new MNNInteractionSettings();
        private readonly object _gate = new object();
        private MNNPresenceSnapshot _snapshot;
        private MNNMultimodalSpeechProcessor _speech;
        private MNNTargetSpeechSession _targetSpeech;
        private MNNPresenceComponent _presence;
        private MNNFaceCameraComponent _camera;
        private Func<float[], CancellationToken, MNNMultimodalSpeechInput> _captureInput;
        private double _clockSeconds;
        private long _clockTicks;
        public MNNVisionContext VisionContext { get; } = new MNNVisionContext();
        public MNNPresenceComponent Presence => _presence != null ? _presence : (_presence = GetComponent<MNNPresenceComponent>());
        public MNNFaceCameraComponent Camera => _camera != null ? _camera : (_camera = GetComponent<MNNFaceCameraComponent>());
        public MNNInteractionSettings ReadSettings() { lock (_gate) return _settings.Snapshot(); }
        public bool UsesVisualSpeech { get { lock (_gate) return _settings.audioVisualSpeech; } }
        public MNNPresenceSnapshot VoicePresence { get { lock (_gate) return _snapshot; } }
        public bool CanStartInteraction { get { lock (_gate) return !_settings.RequiresPresenceForVoice || _snapshot.CanStartInteraction; } }
        public event Action<MNNPresenceSnapshot> Changed;

        public void StartCamera(WebCamTexture camera, IMNNPresenceSource source) => Camera.StartTracking(camera, source);
        public Task StopCameraAsync() => Camera.StopAsync();

        public void Configure(MNNInteractionSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            settings.Validate();
            lock (_gate)
            {
                _settings = settings.Snapshot(); _snapshot = default; _speech = null; _captureInput = null; _targetSpeech = null;
                _clockSeconds = Time.realtimeSinceStartupAsDouble;
                _clockTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            VisionContext.Clear();
            Presence.Configure(settings.ToPresenceOptions(), settings.faceRecognition ? settings.allowedIdentities : null,
                Array.ConvertAll(Array.FindAll(settings.identities, person => !person.allowed && person.face.Length == 512), person => person.id));
            Presence.enabled = settings.visualPresence;
            Camera.BindPresence(Presence);
            Camera.enabled = settings.visualPresence;
            Camera.Configure(settings.camera ?? new MNNCameraSettings());
            Publish(Presence.Current);
        }

        /// <summary>Model and synchronized capture ownership stays with the caller. Reconfigure after settings change.
        /// Capture must return the actual original timestamps/track; never stamp old audio as fresh at recognition time.</summary>
        public void ConfigureSpeech(IMNNTargetSpeechExtractor audioVisual, IMNNTargetSpeechExtractor reference,
            Func<MNNMultimodalSpeechInput, CancellationToken, MNNSeparatedAudio> separate,
            Func<MNNSeparatedAudio, string, int> select,
            Func<float[], CancellationToken, MNNMultimodalSpeechInput> captureInput)
        {
            lock (_gate)
            {
                if (_settings.audioVisualSpeech && audioVisual == null || _settings.referenceSpeaker && reference == null ||
                    _settings.separateSpeakers && (separate == null || select == null))
                    throw new InvalidOperationException("An enabled target capability has no ready provider.");
                _captureInput = captureInput ?? throw new ArgumentNullException(nameof(captureInput));
                _speech = MNNMultimodalSpeechModels.CreateFromProviders(_settings.audioVisualSpeech ? audioVisual : null,
                    _settings.referenceSpeaker ? reference : null, _settings.separateSpeakers ? separate : null,
                    _settings.separateSpeakers ? select : null, _settings.RequiresPresenceForVoice);
            }
        }

        /// <summary>Recognition-worker entry. Null rejects a turn before ASR; a missing enabled provider is an error.</summary>
        public Task<float[]> PrepareVoiceAsync(float[] samples, CancellationToken token) => PrepareVoiceAsync(samples, 0, token);

        /// <summary>Attach a fully loaded caller-owned target session before capture starts. Stop workers before releasing it.</summary>
        public void ConfigureTargetSpeech(MNNTargetSpeechSession session)
        {
            lock (_gate) _targetSpeech = session ?? throw new ArgumentNullException(nameof(session));
        }

        public Task<float[]> PrepareVoiceAsync(float[] samples, long captureStartedAtTicks, CancellationToken token) =>
            PrepareVoiceAsync(samples, captureStartedAtTicks, null, token);

        public Task<float[]> PrepareVoiceAsync(float[] samples, long captureStartedAtTicks, string admittedTrack, CancellationToken token)
        {
            MNNMultimodalSpeechProcessor speech;
            MNNTargetSpeechSession target;
            Func<float[], CancellationToken, MNNMultimodalSpeechInput> capture;
            MNNPresenceSnapshot snapshot;
            MNNInteractionSettings settings;
            double now;
            lock (_gate)
            {
                speech = _speech; target = _targetSpeech; capture = _captureInput; snapshot = _snapshot; settings = _settings;
                now = _clockSeconds + (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _clockTicks) / System.Diagnostics.Stopwatch.Frequency;
            }
            token.ThrowIfCancellationRequested();
            // Only an already admitted visual turn can use same-track presence grace.
            if (admittedTrack != null && (!settings.audioVisualSpeech || admittedTrack != snapshot.TrackId))
                return Task.FromResult<float[]>(null);
            bool admitted = snapshot.CanStartInteraction || admittedTrack != null && snapshot.KeepCurrentInteraction;
            if (settings.RequiresPresenceForVoice && (!admitted || now - snapshot.EvaluatedAt > .75)) return Task.FromResult<float[]>(null);
            if (!settings.audioVisualSpeech && !settings.referenceSpeaker && !settings.separateSpeakers && !settings.UsesVoiceIdentity) return Task.FromResult(samples);
            if (target != null) return target.PrepareVoiceAsync(samples, captureStartedAtTicks, snapshot.TrackId, token);
            if (speech == null || capture == null) throw new InvalidOperationException("Configure synchronized speech providers before enabling target pickup.");
            var input = capture(samples, token);
            // The capture adapter supplies a finished block; presence tick time and input clock must be the same.
            var result = speech.Process(input, snapshot, now, token);
            return Task.FromResult(result.Route == MNNMultimodalSpeechRoute.Rejected ? null : result.Audio);
        }

        private void OnEnable()
        {
            Presence.Changed += Publish;
            Camera.FrameCaptured += CaptureImage;
            Publish(Presence.Current);
        }
        private void CaptureImage(MNNRgbImage image, double capturedAt)
        {
            lock (_gate)
                if (_settings.visualPresence && _settings.imageContext && _snapshot.CanStartInteraction)
                    VisionContext.Update(image, capturedAt, _snapshot.TrackId);
        }
        private void Update() { if (Presence.enabled) Publish(Presence.Current); }
        private void Publish(MNNPresenceSnapshot snapshot)
        {
            bool changed;
            lock (_gate)
            {
                changed = _snapshot.State != snapshot.State || _snapshot.TrackId != snapshot.TrackId ||
                    _snapshot.CanStartInteraction != snapshot.CanStartInteraction;
                _snapshot = snapshot;
            }
            if (!snapshot.CanStartInteraction) VisionContext.Clear();
            if (changed) Changed?.Invoke(snapshot);
        }
        private void OnDisable()
        {
            Presence.Changed -= Publish;
            Camera.FrameCaptured -= CaptureImage;
            lock (_gate) { _snapshot = default; _speech = null; _captureInput = null; _targetSpeech = null; }
            VisionContext.Clear();
        }
    }
}
