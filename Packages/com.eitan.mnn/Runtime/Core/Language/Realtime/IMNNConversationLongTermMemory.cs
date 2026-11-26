using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MNN.Unity
{
    /// <summary>Application-owned recall. Identity is captured once, before admitting a turn.</summary>
    public interface IMNNConversationMemoryContext
    {
        IMNNConversationLongTermMemory LongTermMemory { get; }
        string ResolveMemoryPerson(bool voice, float[] audio);
    }

    public sealed class MNNConversationRecall
    {
        public string Scope { get; }
        public string Context { get; }
        public long Revision { get; }
        public MNNConversationRecall(string scope, string context, long revision = 0)
        { Scope = scope ?? throw new ArgumentNullException(nameof(scope)); Context = context ?? ""; Revision = revision; }
    }

    /// <summary>Optional auxiliary generation route. Agent adapters bypass planners, tools and cloud acquisition.</summary>
    public interface IMNNConversationMemorySummaryProvider
    {
        Task GenerateMemorySummaryAsync(IReadOnlyList<MNNOpenAIMessage> prompt, Func<string, Task> delta, CancellationToken token);
    }

    public interface IMNNConversationLongTermMemory
    {
        MNNConversationRecall Recall(string personId);
        void Record(MNNConversationRecall recall, string user, string assistant);
        Task SummarizeAsync(Func<IReadOnlyList<MNNOpenAIMessage>, CancellationToken, Task<string>> generate, CancellationToken token);
        void ReportFailure(string message);
    }
}
