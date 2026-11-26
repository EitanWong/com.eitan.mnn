using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MNN.Unity
{
    public partial class MNNConversationRuntime
    {
        private MNNConversationRecall _recall;
        private long _recallRevision;
        private string _recallScope, _memoryUser, _memoryAssistant;
        private Task _memorySummary = Task.CompletedTask;
        private CancellationTokenSource _memoryCancellation;
        private IMNNConversationLongTermMemory LongTermMemory => (_context as IMNNConversationMemoryContext)?.LongTermMemory;

        private void RecallPerson(bool voice, float[] audio)
        {
            var context = _context as IMNNConversationMemoryContext;
            _recall = context?.LongTermMemory?.Recall(context.ResolveMemoryPerson(voice, audio));
            if (_recall == null) return;
            // Never pass one person's short-term conversation to the next person.
            if (_recallScope != _recall.Scope || _recallRevision != _recall.Revision) Memory.Reset();
            _recallScope = _recall.Scope; _recallRevision = _recall.Revision;
        }

        private void RememberCompletedTurn()
        {
            if (_recall == null || string.IsNullOrWhiteSpace(_memoryUser) || string.IsNullOrWhiteSpace(_memoryAssistant)) return;
            try
            {
                LongTermMemory.Record(_recall, _memoryUser, _memoryAssistant);
                ScheduleMemorySummary();
            }
            catch (Exception error) { LongTermMemory.ReportFailure(error.Message); }
        }

        private void ScheduleMemorySummary()
        {
            lock (_sync)
            {
                if (LongTermMemory == null || _stopped || !_memorySummary.IsCompleted || !(_providers.Model is IMNNConversationTextProvider)) return;
                _memoryCancellation?.Dispose();
                _memoryCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                _memoryCancellation.CancelAfter(TimeSpan.FromSeconds(20));
                var token = _memoryCancellation.Token;
                _memorySummary = Task.Run(async () =>
                {
                    try { await LongTermMemory.SummarizeAsync(GenerateMemorySummaryAsync, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                    catch (Exception error) { LongTermMemory.ReportFailure(error.Message); }
                });
            }
        }

        public Task RetryMemorySummaryAsync()
        {
            lock (_sync)
            {
                if (_stopped || !_responseTask.IsCompleted) return Task.CompletedTask;
                ScheduleMemorySummary();
                return _memorySummary;
            }
        }

        private async Task<string> GenerateMemorySummaryAsync(IReadOnlyList<MNNOpenAIMessage> prompt, CancellationToken token)
        {
            await _modelGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var text = new StringBuilder();
                Func<string, Task> append = delta =>
                {
                    token.ThrowIfCancellationRequested();
                    if (text.Length + (delta?.Length ?? 0) > 8192) throw new InvalidOperationException("Memory summary exceeds its budget.");
                    text.Append(delta); return Task.CompletedTask;
                };
                if (_providers.Model is IMNNConversationMemorySummaryProvider summary)
                    await summary.GenerateMemorySummaryAsync(prompt, append, token).ConfigureAwait(false);
                else await ((IMNNConversationTextProvider)_providers.Model).GenerateAsync(prompt, null, 16000, append, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return text.ToString();
            }
            finally { _modelGate.Release(); }
        }

        private async Task JoinMemorySummaryAsync()
        {
            Task task; CancellationTokenSource cancellation;
            lock (_sync) { task = _memorySummary; cancellation = _memoryCancellation; }
            CancelAssistanceSource(cancellation);
            await task.ConfigureAwait(false);
        }
    }
}
