using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MNN.Unity
{
    /// <summary>One serialized utterance worker, bounded model windows and a stable target within each turn.
    /// Visual extraction takes priority; reference extraction and separation are fallbacks, not repeated cascades.</summary>
    public sealed class MNNTargetSpeechSession : IDisposable
    {
        private const int WindowSamples = 32000;
        private const int HopSamples = 28800;
        private readonly MNNInteractionSettings _settings;
        private readonly MNNAcousticSettings _acoustics;
        private readonly IMNNTargetSpeechModels _models;
        private readonly SemaphoreSlim _worker = new SemaphoreSlim(1, 1);
        private float[] _identity;
        private string _track;
        private bool _referenceReady, _trackNeedsVisual, _closed;
        private bool _restoredIdentity;
        private long _visualCalls, _referenceCalls, _separationCalls, _workTicks, _reusedWindows;
        private long _cachedStart;
        private string _cachedTrack;
        private readonly List<PreparedWindow> _prepared = new List<PreparedWindow>();
        private string _lastReason = "Waiting for isolated target speech.";
        public MNNVisualSpeechBuffer VisualFrames { get; } = new MNNVisualSpeechBuffer(1600);
        public string Diagnostics => "visual=" + Interlocked.Read(ref _visualCalls) + "; reference=" + Interlocked.Read(ref _referenceCalls) +
            "; separation=" + Interlocked.Read(ref _separationCalls) + "; reused=" + Interlocked.Read(ref _reusedWindows) + "; compute ms=" +
            (Interlocked.Read(ref _workTicks) * 1000.0 / Stopwatch.Frequency).ToString("F1") + "; " + Volatile.Read(ref _lastReason);

        public MNNTargetSpeechSession(MNNInteractionSettings settings, MNNAcousticSettings acoustics, IMNNTargetSpeechModels models)
        {
            _settings = (settings ?? throw new ArgumentNullException(nameof(settings))).Snapshot();
            _acoustics = (acoustics ?? throw new ArgumentNullException(nameof(acoustics))).Snapshot();
            _settings.Validate(); _acoustics.Validate();
            _models = models ?? throw new ArgumentNullException(nameof(models));
        }

        public static MNNTargetSpeechSession Load(string root, MNNInteractionSettings settings, MNNAcousticSettings acoustics,
            CancellationToken token = default)
        {
            settings = (settings ?? throw new ArgumentNullException(nameof(settings))).Snapshot();
            acoustics = (acoustics ?? throw new ArgumentNullException(nameof(acoustics))).Snapshot();
            return new MNNTargetSpeechSession(settings, acoustics, MNNTargetSpeechModels.Load(root, settings, acoustics, token));
        }

        /// <summary>Copy the fixed target identity before replacing an input device; never exports raw speech.</summary>
        public async Task<float[]> CaptureTargetIdentityAsync(CancellationToken token = default)
        {
            await _worker.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_closed) throw new ObjectDisposedException(nameof(MNNTargetSpeechSession));
                return _identity == null ? null : (float[])_identity.Clone();
            }
            finally { _worker.Release(); }
        }

        /// <summary>Restore before starting new input. Reference extraction is re-enrolled from the first matching isolated voice.</summary>
        public async Task RestoreTargetIdentityAsync(float[] identity, CancellationToken token = default)
        {
            var copy = identity == null ? null : (float[])identity.Clone();
            ValidateIdentity(copy);
            await _worker.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_closed) throw new ObjectDisposedException(nameof(MNNTargetSpeechSession));
                if (_identity != null) throw new InvalidOperationException("Restore the target before new input is processed.");
                _identity = copy;
                _restoredIdentity = true;
                _referenceReady = false;
                _trackNeedsVisual = _settings.audioVisualSpeech;
            }
            finally { _worker.Release(); }
        }

        /// <summary>Capture start is a current-process Stopwatch timestamp. Zero/unknown timing cannot qualify visual input.
        /// The caller has already applied presence admission. No Unity APIs run on this worker.</summary>
        public async Task<float[]> PrepareVoiceAsync(float[] samples, long captureStartedAtTicks, string track, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (samples == null || samples.Length < 4000) return null;
            if (samples.Length > 16000 * 60) throw new ArgumentException("Supply at most 60 seconds of speech.", nameof(samples));
            MNNMultimodalSpeechInput.ValidatePcm(samples);
            await _worker.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_closed) throw new ObjectDisposedException(nameof(MNNTargetSpeechSession));
                return await Task.Run(() => Prepare(samples, captureStartedAtTicks, track, token), token).ConfigureAwait(false);
            }
            finally { _worker.Release(); }
        }

        /// <summary>Apply voice access rules to an explicit recording without requiring a timed camera track.</summary>
        public async Task<bool> IsVoiceAllowedAsync(float[] samples, CancellationToken token)
        {
            if (samples == null || samples.Length < 4000 || samples.Length > 16000 * 60) return false;
            MNNMultimodalSpeechInput.ValidatePcm(samples);
            await _worker.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_closed) throw new ObjectDisposedException(nameof(MNNTargetSpeechSession));
                return await Task.Run(() =>
                {
                    if (!HasSpeech(samples)) return false;
                    var identity = _models.Encode(samples, token); ValidateIdentity(identity);
                    return IsAllowed(identity);
                }, token).ConfigureAwait(false);
            }
            finally { _worker.Release(); }
        }

        /// <summary>Recognize this isolated utterance, never the session's cached target anchor.</summary>
        public async Task<string> RecognizePersonAsync(float[] samples, CancellationToken token)
        {
            if (samples == null || samples.Length < 4000 || samples.Length > 16000 * 60) return null;
            MNNMultimodalSpeechInput.ValidatePcm(samples);
            await _worker.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_closed) throw new ObjectDisposedException(nameof(MNNTargetSpeechSession));
                return await Task.Run(() => !HasSpeech(samples) ? null : MNNPersonIdentityMatch.Voice(
                    _settings.identities, _models.Encode(samples, token), _settings.targetSpeakerSimilarity, _acoustics.speakerMargin), token).ConfigureAwait(false);
            }
            finally { _worker.Release(); }
        }

        private float[] Prepare(float[] samples, long ticks, string track, CancellationToken token)
        {
            long started = Stopwatch.GetTimestamp();
            try
            {
                bool newTurn = ticks <= 0 || _cachedStart != ticks;
                if (newTurn && _settings.automaticSpeakerSelection && !_restoredIdentity)
                { _identity = null; _referenceReady = false; _trackNeedsVisual = _settings.audioVisualSpeech; }
                if (_settings.audioVisualSpeech)
                {
                    if (string.IsNullOrEmpty(track) || ticks <= 0) return Reject("No timed visual target.");
                    if (_track != track) { _track = track; _trackNeedsVisual = true; }
                }
                if (ticks <= 0 || _cachedStart != ticks || _cachedTrack != track)
                { _prepared.Clear(); _cachedStart = ticks; _cachedTrack = track; }
                var output = new float[samples.Length];
                for (int offset = 0; offset < samples.Length; offset += HopSamples)
                {
                    token.ThrowIfCancellationRequested();
                    int count = Math.Min(WindowSamples, samples.Length - offset);
                    var window = new float[count]; Array.Copy(samples, offset, window, 0, count);
                    double capturedAt = ticks / (double)Stopwatch.Frequency + offset / 16000.0;
                    int slot = offset / HopSamples;
                    while (_prepared.Count <= slot) _prepared.Add(null);
                    var previous = ticks > 0 ? _prepared[slot] : null;
                    bool reused = previous != null && Same(window, previous.Input);
                    // Endpoint padding carries timing, not another speaker. It must not reject
                    // the preceding speech or invoke models on an entirely silent window.
                    var selected = reused ? previous.Output : !HasEnergy(window) ? new float[count] : Select(window, capturedAt, track, token);
                    if (selected == null) return null;
                    if (selected.Length != count) throw new InvalidOperationException("Target provider changed the sample clock.");
                    MNNMultimodalSpeechInput.ValidatePcm(selected);
                    if (reused) Interlocked.Increment(ref _reusedWindows);
                    else if (ticks > 0) _prepared[slot] = new PreparedWindow(window, (float[])selected.Clone());
                    int shared = offset == 0 ? 0 : Math.Min(WindowSamples - HopSamples, count);
                    for (int i = 0; i < count; ++i)
                    {
                        float blend = i < shared ? (i + 1f) / (shared + 1) : 1;
                        output[offset + i] = output[offset + i] * (1 - blend) + selected[i] * blend;
                    }
                    if (offset + count == samples.Length) break;
                }
                if (!HasSpeech(output)) return Reject("No qualified target speech in the recording.");
                Volatile.Write(ref _lastReason, "Accepted isolated target speech.");
                return output;
            }
            finally { Interlocked.Add(ref _workTicks, Stopwatch.GetTimestamp() - started); }
        }

        private float[] Select(float[] mixture, double capturedAt, string track, CancellationToken token)
        {
            // Bootstrap a visual target only from synchronized lip-conditioned extraction.
            if (_settings.audioVisualSpeech)
            {
                var frames = VisualFrames.Read(capturedAt, mixture.Length, track);
                if (frames != null)
                {
                    var target = Normalize(_models.ExtractVisual(mixture, frames, token), mixture.Length);
                    Interlocked.Increment(ref _visualCalls);
                    if (!HasSpeech(target)) return Reject("Visual target has insufficient speech energy.");
                    // Geometry pins this automatic, visual-only turn. Do not enroll from
                    // one short window and use that unstable embedding to reject its tail.
                    if (_settings.automaticSpeakerSelection && !_restoredIdentity && !_settings.UsesVoiceIdentity &&
                        !_settings.referenceSpeaker && !_settings.separateSpeakers) return target;
                    if (_identity != null && !Matches(target, token)) return Reject("Visual voice does not match the enrolled target.");
                    if (_identity == null && !Enroll(target, token)) return Reject("Speaker is not allowed.");
                    else EnsureReference(target, token);
                    _trackNeedsVisual = false;
                    return target;
                }
                if (_identity == null || _trackNeedsVisual) return Reject("Waiting for synchronized target-face frames.");
            }
            if (_settings.referenceSpeaker && _referenceReady)
            {
                var target = Normalize(_models.ExtractReference(mixture, token), mixture.Length);
                Interlocked.Increment(ref _referenceCalls);
                if (HasSpeech(target) && Matches(target, token)) return target;
            }
            if (!_settings.separateSpeakers && (_settings.audioVisualSpeech || _identity != null) &&
                !(_settings.referenceSpeaker && !_referenceReady))
                return Reject("No qualified target extraction route.");
            var candidates = _models.Separate(mixture, token);
            Interlocked.Increment(ref _separationCalls);
            if (candidates == null || candidates.Length != 2 || candidates[0]?.Length != mixture.Length || candidates[1]?.Length != mixture.Length)
                throw new InvalidOperationException("Separator must preserve both candidates on the input sample clock.");
            candidates[0] = Normalize(candidates[0], mixture.Length); candidates[1] = Normalize(candidates[1], mixture.Length);
            if (!MNNAudioMixtureContribution.TryEstimate(mixture, candidates[0], candidates[1], out float first, out float second))
                return Reject("Separated sources do not explain the mixture.");
            int slot;
            if (_identity == null)
            {
                // Audio-only bootstrap: require a clear main speaker, then keep that identity.
                slot = new MNNAutomaticSpeakerSelector(_acoustics.speakerMinimum, _acoustics.speakerMargin)
                    .Select(new[] { first, second }, null, capturedAt);
            }
            else
            {
                float a = Similarity(candidates[0], token), b = Similarity(candidates[1], token);
                slot = Math.Max(a, b) < _settings.targetSpeakerSimilarity || Math.Abs(a - b) < _acoustics.speakerMargin ? -1 : a > b ? 0 : 1;
            }
            if (slot < 0 || !HasSpeech(candidates[slot])) return Reject("Target speaker is absent or ambiguous.");
            if (_identity == null && !Enroll(candidates[slot], token)) return Reject("Speaker is not allowed.");
            else EnsureReference(candidates[slot], token);
            return candidates[slot];
        }

        private bool Enroll(float[] target, CancellationToken token)
        {
            // Keep a fixed anchor; never drift toward a louder bystander over successive turns.
            var identity = _models.Encode(target, token);
            ValidateIdentity(identity);
            if (!IsAllowed(identity)) return false;
            EnsureReference(target, token);
            token.ThrowIfCancellationRequested();
            _identity = (float[])identity.Clone();
            return true;
        }

        private bool IsAllowed(float[] identity)
        {
            bool MatchesIdentity(MNNInteractionIdentity person) => person.voice.Length == identity.Length &&
                MNNSpeakerEmbedding.Similarity(person.voice, identity) >= _settings.targetSpeakerSimilarity;
            if (Array.Exists(_settings.identities, person => !person.allowed && MatchesIdentity(person))) return false;
            return !_settings.voiceRecognition || Array.Exists(_settings.identities, person => person.allowed && MatchesIdentity(person));
        }

        private void EnsureReference(float[] target, CancellationToken token)
        {
            if (!_settings.referenceSpeaker || _referenceReady) return;
            _models.EnrollReference(target, token);
            token.ThrowIfCancellationRequested();
            _referenceReady = true;
        }

        private static void ValidateIdentity(float[] identity)
        {
            if (identity == null || identity.Length == 0) throw new InvalidOperationException("Speaker encoder returned no identity.");
            double energy = 0;
            foreach (float value in identity)
            {
                if (float.IsNaN(value) || float.IsInfinity(value)) throw new InvalidOperationException("Speaker identity must be finite.");
                energy += value * value;
            }
            if (energy <= 1e-12) throw new InvalidOperationException("Speaker identity has no usable energy.");
        }

        private bool Matches(float[] audio, CancellationToken token) => Similarity(audio, token) >= _settings.targetSpeakerSimilarity;
        private float Similarity(float[] audio, CancellationToken token) => !HasSpeech(audio) ? -1 : MNNSpeakerEmbedding.Similarity(_identity, _models.Encode(audio, token));
        private float[] Reject(string reason) { Volatile.Write(ref _lastReason, reason); return null; }
        private static float[] Normalize(float[] samples, int expected)
        {
            if (samples == null || samples.Length != expected) throw new InvalidOperationException("Target provider changed the sample clock.");
            return MNNAcousticSpeakerSelection.Normalize(samples);
        }
        private static bool Same(float[] a, float[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; ++i) if (a[i] != b[i]) return false;
            return true;
        }
        private sealed class PreparedWindow
        {
            internal readonly float[] Input, Output;
            internal PreparedWindow(float[] input, float[] output) { Input = input; Output = output; }
        }
        private static bool HasSpeech(float[] audio)
            => audio.Length >= 640 && HasEnergy(audio);
        private static bool HasEnergy(float[] audio)
        {
            double energy = 0;
            foreach (float value in audio) energy += value * value;
            return audio.Length > 0 && energy / audio.Length > 1e-7;
        }

        public async Task ReleaseAsync()
        {
            await _worker.WaitAsync().ConfigureAwait(false);
            try { await Task.Run(DisposeCore).ConfigureAwait(false); }
            finally { _worker.Release(); }
        }
        public void Dispose()
        {
            if (!_worker.Wait(0)) throw new InvalidOperationException("Await ReleaseAsync while target inference is running.");
            try { DisposeCore(); } finally { _worker.Release(); }
        }
        private void DisposeCore()
        {
            if (_closed) return;
            _models.Dispose(); _closed = true; _identity = null; _referenceReady = false; _prepared.Clear(); VisualFrames.Clear();
        }
    }
}
