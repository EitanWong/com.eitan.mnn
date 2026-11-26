using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MNN.Unity;
using NUnit.Framework;
using UnityEngine;

namespace MNN.Unity.Tests
{
    public sealed class PersonalMemoryTests
    {
        private string _directory, _path;
        private MNNPersonalMemory _memory;
        private static MNNInteractionIdentity[] People => new[] {
            new MNNInteractionIdentity { id = "lin", displayName = "小林" },
            new MNNInteractionIdentity { id = "chen", displayName = "小陈" } };
        [SetUp] public void SetUp()
        {
            _directory = Path.Combine(Environment.GetEnvironmentVariable("SIRIAI_MEMORY_ARTIFACTS") ??
                Path.GetFullPath(Path.Combine(Application.dataPath, "..", "TestArtifacts~", "PeopleMemoryTests")), Guid.NewGuid().ToString("N"));
            _path = Path.Combine(_directory, "memory.json");
            _memory = new MNNPersonalMemory(_path); _memory.UpdatePeople(People);
        }
        [TearDown] public void TearDown() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
        [Test] public void PersonalRecallPersistsAndNeverIncludesAnotherPersonsTurns()
        {
            var lin = _memory.Recall("lin");
            _memory.Record(lin, "我喜欢乌龙茶", "我记住了。");
            var loaded = new MNNPersonalMemory(_path);
            StringAssert.Contains("乌龙茶", loaded.Recall("lin").Context);
            StringAssert.DoesNotContain("乌龙茶", loaded.Recall("chen").Context);
            StringAssert.Contains("小林", lin.Context);
            Assert.AreEqual(1, loaded.PendingCount);
            Assert.AreNotEqual(loaded.Recall(null).Scope, loaded.Recall(null).Scope);
            TestContext.WriteLine("lin=小林/乌龙茶; chen=isolated; restart pending=1; guest=isolated");
        }
        [Test] public void SummaryMergesPreviousPortraitAndCommitsOnlyItsCapturedBatch()
        {
            _memory.Record(_memory.Recall("lin"), "我喜欢乌龙茶", "好的");
            _memory.SummarizeAsync((prompt, token) => Task.FromResult("{\"aiMemory\":\"认真倾听\",\"personMemory\":\"喜欢乌龙茶\"}"), CancellationToken.None).GetAwaiter().GetResult();
            _memory.Record(_memory.Recall("lin"), "我周末跑步", "了解");
            _memory.SummarizeAsync((prompt, token) =>
            {
                StringAssert.Contains("喜欢乌龙茶", prompt[1].Text);
                StringAssert.Contains("周末跑步", prompt[1].Text);
                _memory.Record(_memory.Recall("lin"), "下一轮尚未总结", "好的");
                return Task.FromResult("{\"aiMemory\":\"认真倾听\",\"personMemory\":\"喜欢乌龙茶，周末跑步\"}");
            }, CancellationToken.None).GetAwaiter().GetResult();
            Assert.AreEqual("喜欢乌龙茶，周末跑步", new MNNPersonalMemory(_path).PersonMemory("lin"));
            Assert.AreEqual("认真倾听", _memory.AiMemory);
            Assert.AreEqual(1, _memory.PendingCount);
            Assert.AreEqual(3, _memory.PersonTurns("lin"));
            TestContext.WriteLine("portrait=喜欢乌龙茶，周末跑步; ai=认真倾听; new pending turn preserved=1");
        }
        [Test] public void CancelledAndMalformedSummariesRetainDurableInput()
        {
            _memory.Record(_memory.Recall("lin"), "我在学习绘画", "好的");
            Assert.Throws<OperationCanceledException>(() => _memory.SummarizeAsync((p, t) => throw new OperationCanceledException(), CancellationToken.None).GetAwaiter().GetResult());
            Assert.Throws<FormatException>(() => _memory.SummarizeAsync((p, t) => Task.FromResult("{}"), CancellationToken.None).GetAwaiter().GetResult());
            Assert.AreEqual(1, new MNNPersonalMemory(_path).PendingCount);
            Assert.IsEmpty(_memory.PersonMemory("lin"));
        }
        [Test] public void ForgetDuringSummaryRejectsLateWritesAndOldTurnHandles()
        {
            var old = _memory.Recall("lin"); _memory.Record(old, "旧资料", "好的");
            _memory.SummarizeAsync((p, t) =>
            {
                _memory.Forget("lin");
                return Task.FromResult("{\"aiMemory\":\"旧资料\",\"personMemory\":\"旧资料\"}");
            }, CancellationToken.None).GetAwaiter().GetResult();
            _memory.Record(old, "旧轮次返回", "不应恢复");
            Assert.AreEqual(0, _memory.PendingCount);
            Assert.IsEmpty(new MNNPersonalMemory(_path).PersonMemory("lin"));
            Assert.IsEmpty(_memory.AiMemory);
        }
        [Test] public void RenameKeepsMemoryButRemovingPersonDeletesTheirPortraitAndPendingTurns()
        {
            _memory.Record(_memory.Recall("lin"), "保留这段记忆", "好的");
            var people = People; people[0].displayName = "林同学"; _memory.UpdatePeople(people);
            StringAssert.Contains("保留这段记忆", _memory.Recall("lin").Context);
            StringAssert.Contains("林同学", _memory.Recall("lin").Context);
            _memory.UpdatePeople(new[] { people[1] });
            Assert.AreEqual(0, _memory.PendingCount); Assert.IsNull(_memory.PersonName("lin"));
        }
        [Test] public void PausingStopsRecallAndWritesWithoutDeletingExistingPortrait()
        {
            _memory.Record(_memory.Recall("lin"), "已保存对话", "好的");
            _memory.Enabled = false;
            _memory.Record(_memory.Recall("lin"), "暂停时不记忆", "好的");
            Assert.AreEqual(1, _memory.PendingCount);
            StringAssert.DoesNotContain("已保存对话", _memory.Recall("lin").Context);
            _memory.Enabled = true;
            StringAssert.Contains("已保存对话", _memory.Recall("lin").Context);
        }
        [Test] public void RealRuntimeSwitchesPeopleAndCancelsBackgroundWorkBeforeNextReply()
        {
            using (var conversation = new PersonalMemoryConversation(_memory))
            {
                conversation.Send("lin", "我的秘密是乌龙茶");
                Assert.True(conversation.WaitForSummary(), "A completed turn should automatically start auxiliary summarization.");
                conversation.Send("chen", "你好，我是小陈");
                StringAssert.DoesNotContain("乌龙茶", conversation.Prompts[1]);
                StringAssert.Contains("小陈", conversation.Prompts[1]);
                conversation.Send("lin", "我喜欢什么？");
                StringAssert.Contains("乌龙茶", conversation.Prompts[2]);
                StringAssert.DoesNotContain("你好，我是小陈", conversation.Prompts[2]);
                _memory.Forget();
                conversation.Send("lin", "清除以后");
                StringAssert.DoesNotContain("乌龙茶", conversation.Prompts[3]);
                conversation.Send(null, "访客提问");
                StringAssert.DoesNotContain("清除以后", conversation.Prompts[4]);
                Assert.AreEqual(1, _memory.PendingCount, "Only the post-clear registered turn is recorded.");
                TestContext.WriteLine("runtime: lin -> chen isolated -> lin recalled -> forget erased prompt -> guest isolated; summary cancellation joined");
            }
        }

        [Test] public void PersonalNamesCannotBeCommittedToSharedAiMemory()
        {
            _memory.Record(_memory.Recall("lin"), "我喜欢乌龙茶", "好的");
            Assert.Throws<FormatException>(() => _memory.SummarizeAsync((p, t) => Task.FromResult(
                "{\"aiMemory\":\"小林喜欢乌龙茶\",\"personMemory\":\"喜欢乌龙茶\"}"), CancellationToken.None).GetAwaiter().GetResult());
            Assert.IsEmpty(_memory.AiMemory); Assert.AreEqual(1, _memory.PendingCount);
        }

        [Test] public void StaleWriterCannotOverwriteAnotherStoresCommittedTurns()
        {
            var stale = new MNNPersonalMemory(_path);
            _memory.Record(_memory.Recall("lin"), "最新已提交记录", "好的");
            Assert.Throws<IOException>(() => stale.Record(stale.Recall("chen"), "陈旧写入", "好的"));
            var loaded = new MNNPersonalMemory(_path);
            Assert.AreEqual(1, loaded.PendingCount);
            StringAssert.Contains("最新已提交记录", loaded.Recall("lin").Context);
            StringAssert.DoesNotContain("陈旧写入", loaded.Recall("chen").Context);
        }

        [Test] public void ConflictingAndAmbiguousBiometricsRemainUnverified()
        {
            var people = People; people[0].voice = new[] { 1f, 0f }; people[1].voice = new[] { 0f, 1f };
            Assert.AreEqual("lin", MNNPersonIdentityMatch.Voice(people, new[] { 1f, 0f }, .65f, .1f));
            Assert.IsNull(MNNPersonIdentityMatch.Voice(people, new[] { 1f, 1f }, .65f, .1f));
            Assert.IsNull(MNNPersonIdentityMatch.Combine("lin", "chen", true));
            Assert.IsNull(MNNPersonIdentityMatch.Combine("lin", null, true));
            Assert.AreEqual("lin", MNNPersonIdentityMatch.Combine("lin", null, false));
            people[0].allowed = false;
            Assert.IsNull(MNNPersonIdentityMatch.Voice(people, new[] { 1f, 0f }, .65f, .1f));
        }
    }
}
