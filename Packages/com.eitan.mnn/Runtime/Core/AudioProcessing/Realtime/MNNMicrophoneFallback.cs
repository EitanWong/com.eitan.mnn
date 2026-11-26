using System;
using System.Collections.Generic;

namespace MNN.Unity
{
    /// <summary>Control-thread input retry order. Silence is deliberately not a failure signal.</summary>
    public sealed class MNNMicrophoneFallback
    {
        private readonly Dictionary<string, Failure> _failures = new Dictionary<string, Failure>(StringComparer.Ordinal);
        private long _order;
        public void Failed(string device, double now) => _failures[device ?? ""] = new Failure(now + 5, ++_order);

        /// <summary>Returns null while every input is absent or cooling down; caller re-enumerates later.</summary>
        public string Select(string preferred, string[] available, double now)
        {
            if (available == null || available.Length == 0) return null;
            if (!string.IsNullOrEmpty(preferred) && Array.IndexOf(available, preferred) >= 0 && !_failures.ContainsKey(preferred)) return preferred;
            foreach (string device in available)
                if (!string.IsNullOrEmpty(device) && !_failures.ContainsKey(device)) return device;
            string selected = null;
            long oldest = long.MaxValue;
            foreach (string device in available)
                if (!string.IsNullOrEmpty(device) && _failures.TryGetValue(device, out var failure) && now >= failure.Until && failure.Order < oldest)
                { selected = device; oldest = failure.Order; }
            return selected;
        }

        private readonly struct Failure
        {
            internal readonly double Until;
            internal readonly long Order;
            internal Failure(double until, long order) { Until = until; Order = order; }
        }
    }

    /// <summary>Capture acquisition failed; distinct from permission, model, output and cleanup errors.</summary>
    public sealed class MNNMicrophoneUnavailableException : InvalidOperationException
    {
        public MNNMicrophoneUnavailableException(string message, Exception inner) : base(message, inner) { }
    }
}
