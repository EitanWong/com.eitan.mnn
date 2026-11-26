using System;

namespace MNN.Unity
{
    /// <summary>Recognition is independent from admission. Ambiguous or blocked matches never select personal memory.</summary>
    public static class MNNPersonIdentityMatch
    {
        public static string Voice(MNNInteractionIdentity[] people, float[] embedding, float threshold, float margin)
        {
            if (embedding == null || embedding.Length == 0) return null;
            string bestId = null; float best = -1, second = -1;
            foreach (var person in people ?? Array.Empty<MNNInteractionIdentity>())
            {
                if (person.voice.Length != embedding.Length) continue;
                float score = MNNSpeakerEmbedding.Similarity(person.voice, embedding);
                if (!person.allowed && score >= threshold) return null;
                if (score > best) { second = best; best = score; bestId = person.allowed ? person.id : null; }
                else if (score > second) second = score;
            }
            return best >= threshold && best - second >= margin ? bestId : null;
        }

        public static string Combine(string face, string voice, bool voiceObserved)
        {
            if (!string.IsNullOrEmpty(face) && !string.IsNullOrEmpty(voice) && face != voice) return null;
            // A registered voice route that fails recognition cannot borrow a nearby face's memory.
            return voiceObserved ? voice : face;
        }
    }
}
