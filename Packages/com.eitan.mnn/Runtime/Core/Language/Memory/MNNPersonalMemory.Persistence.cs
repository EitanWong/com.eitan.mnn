using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace MNN.Unity
{
    public partial class MNNPersonalMemory
    {
        private Document Load()
        {
            if (!File.Exists(_path)) return new Document();
            if (new FileInfo(_path).Length > 16 * 1024 * 1024) throw new InvalidDataException("Memory file exceeds its size limit.");
            var data = JsonUtility.FromJson<Document>(File.ReadAllText(_path, Encoding.UTF8));
            if (data == null || data.version != 1 || data.people == null || data.pending == null || data.aiMemory == null ||
                data.aiMemory.Length > 4096 || data.pending.Count > 128)
                throw new InvalidDataException("Unsupported or incomplete memory file. Original file preserved.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var person in data.people)
                if (person == null || string.IsNullOrWhiteSpace(person.id) || person.summary == null || person.summary.Length > 4096 || !ids.Add(person.id) || person.turns < 0)
                    throw new InvalidDataException("Invalid person memory. Original file preserved.");
            foreach (var turn in data.pending)
                if (turn == null || turn.user == null || turn.assistant == null || turn.user.Length > 8192 || turn.assistant.Length > 8192 || !ids.Contains(turn.personId) || turn.sequence < 1 || turn.sequence > data.sequence)
                    throw new InvalidDataException("Invalid pending memory. Original file preserved.");
            return data;
        }

        private void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            try
            {
                // A second store/process must reload instead of silently overwriting another writer.
                using (var lease = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    if (Load().revision != _persistedRevision) throw new IOException("Memory changed on disk. Reloaded the latest state; retry this operation.");
                    _data.revision = _persistedRevision + 1;
                    string temporary = _path + ".tmp";
                    byte[] bytes = new UTF8Encoding(false).GetBytes(JsonUtility.ToJson(_data, true));
                    using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                    { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
                    if (File.Exists(_path)) File.Replace(temporary, _path, null);
                    else File.Move(temporary, _path);
                    _persistedRevision = _data.revision;
                }
            }
            catch
            {
                _data = Load(); _persistedRevision = _data.revision;
                throw;
            }
        }
    }
}
