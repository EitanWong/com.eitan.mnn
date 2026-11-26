using System;
using System.IO;
using UnityEngine;

namespace MNN.Unity
{
    /// <summary>Optional device-local storage owner. Pass Memory to an IMNNConversationMemoryContext;
    /// the shared conversation runtime owns model scheduling and cancellation.</summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("MNN/Realtime/Personal Memory")]
    public sealed class MNNMemoryComponent : MonoBehaviour
    {
        [SerializeField] private bool automaticMemory = true;
        [SerializeField] private string storageName = "default";
        private MNNPersonalMemory _memory;
        public MNNPersonalMemory Memory
        {
            get
            {
                if (_memory != null) return _memory;
                if (string.IsNullOrWhiteSpace(storageName) || storageName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    storageName == "." || storageName == ".." || storageName.Contains("/") || storageName.Contains("\\"))
                    throw new ArgumentException("Choose a single local memory storage name.");
                string path = Path.Combine(Application.persistentDataPath, "MNN", "Memory", storageName + ".json");
                bool exists = File.Exists(path);
                _memory = new MNNPersonalMemory(path);
                if (!exists) _memory.Enabled = automaticMemory;
                return _memory;
            }
        }
        public bool AutomaticMemory { get => Memory.Enabled; set { automaticMemory = value; Memory.Enabled = value; } }
        public void RegisterPeople(MNNInteractionIdentity[] people) => Memory.UpdatePeople(people);
        public void ForgetPerson(string id) => Memory.Forget(id);
        public void ForgetAll() => Memory.Forget();
    }
}
