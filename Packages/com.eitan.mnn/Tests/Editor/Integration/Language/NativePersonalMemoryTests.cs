using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace MNN.Unity.Tests
{
    [Category("RealModel"), Explicit("Uses an existing local MNN language model; never downloads models.")]
    public sealed class NativePersonalMemoryTests
    {
        [Test] public void InstalledLanguageModelSummarizesAndUpdatesPersonalMemory()
        {
            string directory = Environment.GetEnvironmentVariable("MNN_MEMORY_MODEL");
            string output = Environment.GetEnvironmentVariable("SIRIAI_MEMORY_ARTIFACTS");
            if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(output))
                Assert.Ignore("Set MNN_MEMORY_MODEL and SIRIAI_MEMORY_ARTIFACTS to run real memory inference.");
            Directory.CreateDirectory(output);
            var memory = new MNNPersonalMemory(Path.Combine(output, "native-memory.json"));
            memory.Forget();
            memory.UpdatePeople(new[] { new MNNInteractionIdentity { id = "lin", displayName = "小林" } });
            using (var provider = MNNConversationLocalProviders.Create(MNNConversationModelAdapter.Language, directory,
                new MNNConversationLocalModelOptions { Threads = 4, Backend = MNNBackendType.CPU, Temperature = 0,
                    Thinking = false, SpeechOutput = false, CacheDirectory = Path.Combine(output, "NativeCache") }))
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(100)))
            {
                provider.PrepareAsync(deadline.Token).GetAwaiter().GetResult();
                int count = 0;
                memory.Record(memory.Recall("lin"), "我叫小林。我喜欢乌龙茶，周末去跑步。", "了解。");
                memory.SummarizeAsync(async (prompt, token) =>
                {
                    var result = new StringBuilder();
                    await ((IMNNConversationMemorySummaryProvider)provider).GenerateMemorySummaryAsync(prompt,
                        delta => { result.Append(delta); return Task.CompletedTask; }, token).ConfigureAwait(false);
                    File.WriteAllText(Path.Combine(output, "native-summary-" + ++count + ".json.txt"), result.ToString());
                    TestContext.WriteLine("summary-" + count + "=" + result);
                    return result.ToString();
                }, deadline.Token).GetAwaiter().GetResult();
                StringAssert.Contains("乌龙茶", memory.PersonMemory("lin"));
                StringAssert.Contains("跑步", memory.PersonMemory("lin"));
                Assert.AreEqual(0, memory.PendingCount);
                memory.Record(memory.Recall("lin"), "更正：我现在不喝乌龙茶了，改喝白茶；周末仍然跑步。", "收到更正。");
                memory.SummarizeAsync(async (prompt, token) =>
                {
                    var result = new StringBuilder();
                    await ((IMNNConversationMemorySummaryProvider)provider).GenerateMemorySummaryAsync(prompt,
                        delta => { result.Append(delta); return Task.CompletedTask; }, token).ConfigureAwait(false);
                    File.WriteAllText(Path.Combine(output, "native-summary-" + ++count + ".json.txt"), result.ToString());
                    TestContext.WriteLine("summary-" + count + "=" + result);
                    return result.ToString();
                }, deadline.Token).GetAwaiter().GetResult();
                StringAssert.Contains("白茶", memory.PersonMemory("lin"));
                StringAssert.Contains("跑步", memory.PersonMemory("lin"));
                StringAssert.DoesNotContain("小林", memory.AiMemory);
                Assert.AreEqual(0, memory.PendingCount);
                Assert.AreEqual(memory.PersonMemory("lin"), new MNNPersonalMemory(Path.Combine(output, "native-memory.json")).PersonMemory("lin"));
            }
        }
    }
}
