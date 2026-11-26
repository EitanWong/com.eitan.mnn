using System;

namespace MNN.Unity
{
    public enum MNNPresenceSleepDisplay { Hidden, Dimmed, BlackScreen }

    /// <summary>Independent opt-in capabilities. Enabling a capability requires a ready provider;
    /// defaults never infer camera consent, identity or a lowest-error model without measurement.</summary>
    [Serializable]
    public sealed class MNNInteractionSettings
    {
        public MNNCameraSettings camera = new MNNCameraSettings();
        public bool visualPresence;
        public bool requirePresenceForVoice;
        public bool faceRecognition;
        public bool imageContext = true;
        public bool audioVisualSpeech;
        public bool referenceSpeaker;
        public bool separateSpeakers;
        public bool automaticSpeakerSelection = true;
        public bool voiceRecognition;
        public MNNInteractionIdentity[] identities = Array.Empty<MNNInteractionIdentity>();
        public string audioVisualDirectory = "AV-ConvTasNet-LRS2-16K-MNN";
        public string referenceSpeakerDirectory = "SpExPlus-WSJ02Mix-8K-MNN";
        public int targetThreadCount = 2;
        public float targetSpeakerSimilarity = .6f;
        public bool requireFace = true;
        public float confirmationSeconds = .35f;
        public float graceSeconds = 3;
        public float sleepSeconds = 15;
        public MNNPresenceSleepDisplay sleepDisplay = MNNPresenceSleepDisplay.Hidden;
        public string[] allowedIdentities = Array.Empty<string>();
        public string detectorDirectory = "budaoshou--InsightFace-Det500M-MNN";
        public string recognizerDirectory = "budaoshou--InsightFace-MobileFaceNet-MNN";
        public string measuredConfigurationId;

        /// <summary>Camera preview alone never gates microphone input. Target-specific features retain presence checks.</summary>
        public bool recognizePeople = true;
        public bool UsesFaceIdentity => faceRecognition || Array.Exists(identities ?? Array.Empty<MNNInteractionIdentity>(),
            person => person.face.Length == 512 && (audioVisualSpeech || recognizePeople || !person.allowed));
        public bool UsesVoiceIdentity => voiceRecognition || recognizePeople && Array.Exists(identities ?? Array.Empty<MNNInteractionIdentity>(), person => person.voice.Length > 0) || Array.Exists(identities ?? Array.Empty<MNNInteractionIdentity>(), person => !person.allowed && person.voice.Length > 0);
        public bool RequiresPresenceForVoice => visualPresence && (requirePresenceForVoice || faceRecognition || audioVisualSpeech || Array.Exists(identities ?? Array.Empty<MNNInteractionIdentity>(), person => !person.allowed && person.face.Length == 512));

        public MNNInteractionSettings Snapshot()
        {
            var copy = (MNNInteractionSettings)MemberwiseClone();
            copy.camera = (camera ?? new MNNCameraSettings()).Snapshot();
            copy.allowedIdentities = allowedIdentities == null ? Array.Empty<string>() : (string[])allowedIdentities.Clone();
            copy.identities = Array.ConvertAll(identities ?? Array.Empty<MNNInteractionIdentity>(), identity => identity.Snapshot());
            return copy;
        }

        public void Validate()
        {
            if (targetThreadCount < 1 || targetThreadCount > 8 || float.IsNaN(targetSpeakerSimilarity) ||
                targetSpeakerSimilarity < 0 || targetSpeakerSimilarity > 1)
                throw new ArgumentException("Select a bounded target inference thread count and speaker similarity threshold.");
            (camera ?? new MNNCameraSettings()).Validate();
            ToPresenceOptions();
            if (!Enum.IsDefined(typeof(MNNPresenceSleepDisplay), sleepDisplay)) throw new ArgumentException("Select a sleep display mode.");
            if (faceRecognition && !visualPresence)
                throw new ArgumentException("Face identity restrictions require visual presence.");
            if (audioVisualSpeech && !visualPresence) throw new ArgumentException("Visual speech extraction requires target presence.");
            foreach (var identity in identities ?? Array.Empty<MNNInteractionIdentity>()) identity.Validate();
        }

        public MNNPresenceOptions ToPresenceOptions() => new MNNPresenceOptions(confirmationSeconds,
            graceSeconds: graceSeconds, sleepSeconds: sleepSeconds, requireFace: requireFace);
    }
}
