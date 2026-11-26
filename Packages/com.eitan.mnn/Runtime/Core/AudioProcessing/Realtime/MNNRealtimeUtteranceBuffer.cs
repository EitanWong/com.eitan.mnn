using System;

namespace MNN.Unity
{
    /// <summary>
    /// Single input-owner endpoint buffer. Fixed memory, configurable pre-roll, independent speech/silence budgets.
    /// Silence produces a candidate, not a semantic decision. Resume/gaps invalidate candidate revisions.
    /// Capacity rounds up to a whole 32 ms frame. A full candidate retains PCM while further silence advances its endpoint clock; new speech requires consuming/resetting it.
    /// </summary>
    public sealed class MNNRealtimeUtteranceBuffer
    {
        internal const int MaximumSeconds = 120;
        private readonly float[] _audio;
        private readonly float[] _preRoll;
        private readonly int _minimumSpeech;
        private readonly int _silence;
        private int _length, _speech, _silent, _storedSilence, _preCount;
        private long _revision;
        public long Revision => _revision;
        public int SilenceSamples => _silent;
        public long CaptureStartedAtTicks { get; private set; }
        /// <summary>Any speech has entered the current turn, including speech below the acceptance threshold.</summary>
        public bool HasSpeechStarted => _speech > 0;
        public bool HasSpeech => _speech >= _minimumSpeech;
        public bool IsCandidate => HasSpeech && (_silent >= _silence || _length == _audio.Length);
        public bool IsFull => _length == _audio.Length;
        public MNNRealtimeUtteranceBuffer(int minimumSpeechMilliseconds = 140, int silenceMilliseconds = 550, int maximumSeconds = 30, int preRollMilliseconds = 96)
        {
            if (minimumSpeechMilliseconds < 20 || minimumSpeechMilliseconds > 2000 || silenceMilliseconds < 100 || silenceMilliseconds > 5000 || maximumSeconds < 2 || maximumSeconds > MaximumSeconds)
                throw new ArgumentOutOfRangeException(nameof(maximumSeconds));
            if (preRollMilliseconds < 0 || preRollMilliseconds > 2000) throw new ArgumentOutOfRangeException(nameof(preRollMilliseconds));
            int preRollSamples = ((preRollMilliseconds * 16 + 511) / 512) * 512;
            int capacity = ((maximumSeconds * 16000 + 511) / 512) * 512;
            int confirmedSamples = ((minimumSpeechMilliseconds * 16 + 511) / 512) * 512;
            if (preRollSamples + confirmedSamples > capacity)
                throw new ArgumentException("The recording limit must fit both pre-roll and minimum confirmed speech.", nameof(maximumSeconds));
            _preRoll = new float[preRollSamples];
            _minimumSpeech = minimumSpeechMilliseconds * 16;
            _silence = silenceMilliseconds * 16;
            // The owner consumes whole VAD frames. Keep the complete boundary frame instead
            // of silently discarding its suffix (for example 256 samples at 30 seconds).
            _audio = new float[capacity];
        }
        public void Append(float[] frame, bool speech, bool discontinuity = false) => Append(frame, speech, discontinuity, 0);

        public void Append(float[] frame, bool speech, bool discontinuity, long captureStartedAtTicks)
        {
            if (frame == null || frame.Length < 512) throw new ArgumentException("Supply 512 mono samples at 16 kHz.");
            if (discontinuity) Reset();
            if (IsFull && (speech || !IsCandidate))
                throw new InvalidOperationException("The utterance buffer is full; consume and reset it before appending more audio.");
            if (speech)
            {
                if (_speech == 0)
                    CaptureStartedAtTicks = captureStartedAtTicks <= 0 ? 0 : captureStartedAtTicks -
                        (long)(_preCount * (double)System.Diagnostics.Stopwatch.Frequency / 16000);
                if (_silent > 0 || _speech == 0) ++_revision;
                _silent = _storedSilence = 0;
                if (_length == 0 && _preCount > 0)
                {
                    Array.Copy(_preRoll, 0, _audio, 0, _preCount);
                    _length = _preCount;
                }
                _speech += 512;
            }
            else if (_length > 0)
            {
                _silent = Math.Min(int.MaxValue - 512, _silent) + 512;
                // A slow recognizer must not turn endpoint silence into a recording
                // overflow. Preserve the bounded PCM and keep the silence clock moving.
                if (IsFull) return;
                _storedSilence += 512;
            }
            if (_length > 0 || speech)
            {
                Array.Copy(frame, 0, _audio, _length, 512);
                _length += 512;
                // Discard isolated clicks/noise that never met the speech budget.
                if (!HasSpeech && _silent >= _silence) Reset();
            }
            else if (_preRoll.Length > 0)
            {
                if (_preCount == _preRoll.Length) { Array.Copy(_preRoll, 512, _preRoll, 0, _preRoll.Length - 512); _preCount -= 512; }
                Array.Copy(frame, 0, _preRoll, _preCount, 512);
                _preCount += 512;
            }
        }
        public float[] Snapshot()
            => Snapshot(int.MaxValue);
        /// <summary>Keep speech and internal pauses, bounding only the final VAD-silent tail.</summary>
        public float[] Snapshot(int maximumTrailingSilenceSamples)
        {
            if (maximumTrailingSilenceSamples < 0) throw new ArgumentOutOfRangeException(nameof(maximumTrailingSilenceSamples));
            if (!HasSpeech) throw new InvalidOperationException("No confirmed speech.");
            var copy = new float[_length - Math.Max(0, _storedSilence - maximumTrailingSilenceSamples)];
            Array.Copy(_audio, copy, copy.Length);
            return copy;
        }
        public void Reset() { _length = _speech = _silent = _storedSilence = _preCount = 0; CaptureStartedAtTicks = 0; ++_revision; }
    }
}
