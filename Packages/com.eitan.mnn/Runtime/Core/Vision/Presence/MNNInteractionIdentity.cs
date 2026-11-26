using System;

namespace MNN.Unity
{
    /// <summary>Device-local enrollment. Embeddings are model-specific; an optional bounded PNG thumbnail is stored locally for the management UI; raw recordings are not stored.</summary>
    [Serializable]
    public sealed class MNNInteractionIdentity
    {
        public string id;
        public string displayName = "";
        public string facePreviewPng = "";
        public bool allowed = true;
        public float[] face = Array.Empty<float>();
        public float[] voice = Array.Empty<float>();
        public string faceModel, voiceModel;

        public MNNInteractionIdentity Snapshot() => new MNNInteractionIdentity
        {
            id = id, displayName = displayName ?? "", facePreviewPng = facePreviewPng ?? "", allowed = allowed, faceModel = faceModel, voiceModel = voiceModel,
            face = (float[])(face ?? Array.Empty<float>()).Clone(), voice = (float[])(voice ?? Array.Empty<float>()).Clone()
        };

        public void Validate()
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("An enrollment needs an identifier.");
            if ((displayName?.Length ?? 0) > 64) throw new ArgumentException("A person name must be at most 64 characters.");
            ValidatePreview(facePreviewPng);
            ValidateVector(face, 512); ValidateVector(voice, null);
        }

        private static void ValidatePreview(string preview)
        {
            if (string.IsNullOrEmpty(preview)) return;
            if (preview.Length > 96 * 1024) throw new ArgumentException("Face thumbnail is too large.");
            byte[] png = Convert.FromBase64String(preview);
            if (png.Length < 24 || png[0] != 137 || png[1] != 80 || png[2] != 78 || png[3] != 71 ||
                png[4] != 13 || png[5] != 10 || png[6] != 26 || png[7] != 10)
                throw new ArgumentException("Face thumbnail must be PNG.");
            for (int offset = 16; offset <= 20; offset += 4)
                if (png[offset] != 0 || png[offset + 1] != 0 || png[offset + 2] > 1 ||
                    png[offset + 2] == 1 && png[offset + 3] != 0 || png[offset + 2] == 0 && png[offset + 3] == 0)
                    throw new ArgumentException("Face thumbnail must fit 256 by 256 pixels.");
        }

        private static void ValidateVector(float[] vector, int? size)
        {
            if (vector == null) throw new ArgumentException("Enrollment vectors cannot be null.");
            if (vector.Length == 0) return;
            if (size.HasValue && vector.Length != size.Value) throw new ArgumentException("Incompatible enrollment vector.");
            double energy = 0;
            foreach (float value in vector)
            {
                if (float.IsNaN(value) || float.IsInfinity(value)) throw new ArgumentException("Enrollment must be finite.");
                energy += value * (double)value;
            }
            if (energy <= 1e-12) throw new ArgumentException("Enrollment needs a usable signal.");
        }
    }
}
