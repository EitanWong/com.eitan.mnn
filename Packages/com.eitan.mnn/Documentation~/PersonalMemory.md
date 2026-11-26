# 人员与 AI 长期记忆

`MNNPersonalMemory` 位于 `Runtime/Core/Language/Memory`，提供可复用的本地持久化、人物画像、AI 自身记忆、待总结队列和遗忘操作。`MNNMemoryComponent` 是可选的 Unity 存储组件。SiriAI 通过薄适配器复用这些实现，页面与相机/声纹装配留在应用层。

## 接入

```csharp
using MNN.Unity;

var memory = new MNNPersonalMemory(absoluteMemoryFile);
memory.UpdatePeople(new[] {
    new MNNInteractionIdentity { id = "stable-person-id", displayName = "小林" }
});
memory.Enabled = true;
var recall = memory.Recall("stable-person-id");
// 把 recall.Context 作为附加上下文提供给回复模型。
memory.Record(recall, "我喜欢乌龙茶", "好的，我记住了。");
await memory.SummarizeAsync(generateSummary, cancellationToken);
// generateSummary 接收完整提示词，返回 JSON 字符串，不拥有设备或工具权限。
string portrait = memory.PersonMemory("stable-person-id");
memory.Forget("stable-person-id");
```

`IMNNConversationMemoryContext` 为共享实时运行时提供 `LongTermMemory` 与 `ResolveMemoryPerson`。每轮输入被接纳时固定身份、召回上下文；人员或记忆 revision 变化会清空短期模型历史，避免跨人携带上下文。没有此接口的现有上下文维持原行为。应用负责返回可靠的已登记人员 ID，不能用跟踪号、显示名称或自报姓名冒充生物识别结果。

`MNNConversationRuntime` 在完整回复后记录本轮，在已有模型 gate 上启动低优先级总结。新回复会取消并加入旧总结；停止、重置和释放会等待总结退出。启动时恢复待处理任务，`RetryMemorySummaryAsync` 允许应用主动重试。`IMNNConversationMemorySummaryProvider` 可定制辅助生成：内置混合代理直接使用已准备的本地语言模型，不经过规划器、工具或云端获取。总结不生成聊天消息、TTS 或工具记录。

Unity 应用也可添加 `MNNMemoryComponent`，使用 `AutomaticMemory`、`RegisterPeople`、`ForgetPerson`、`ForgetAll` 与 `Memory`，再将其接入自己的上下文。一个组件的 storageName 对应一份本地文件；文件锁和持久 revision 检测会拒绝陈旧写入。

## 记忆语义

- 人员 ID 是唯一所有权键；重命名保留画像，删除或禁止人员删除其画像和待处理对话。
- 每个人有独立的人物画像与待总结对话；全局 `AiMemory` 仅用于 AI 自身上下文与通用交互经验。总结提示词禁止在全局记忆记录具体人员资料。
- 总结把旧画像与新对话合并，要求保留有用事实、合并更正并标记不确定性。模型输出属于概率生成，事实准确性需要应用评估。
- 每人画像与 AI 自身记忆各最多 4096 字符。每批最多 8 轮，队列最多 128 轮，每条用户/助手文本最多 8192 字符。达到队列上限会报告失败，不静默淘汰未总结输入。
- 每批成功校验后才移除对应 sequence 的待处理记录。取消、非法 JSON 和过期结果保留未提交输入。新加入的轮次不会被旧批次误删。
- 遗忘递增 epoch，晚到的总结和旧 recall 句柄无法恢复已删除记忆；下一轮也不会继续携带遗忘前的短期历史。
- 暂停阻止召回和新增记录，保留已有文件与队列；重新启用后可重试。遗忘与暂停分别对应明确操作。
- 文件通过同目录临时文件、Flush 和原子替换保存；损坏或超限文件会保留并报告错误，不自动覆盖。并发陈旧写入失败后重载已提交状态。

## SiriAI

设置中「人员管理」使用独立人员图标，录入确认步骤可填写姓名，同一人员可分别更新人脸与声纹。人员页显示该人员画像，独立「Memory／记忆」页展示 AI 自身记忆、人员画像、当前交流对象、后台状态、暂停、重试和两步清除。

声音识别使用本轮隔离后的语音，不借用会话中缓存的目标声纹。`MNNPersonIdentityMatch` 用相似度和间隔拒绝模糊或禁止匹配；脸声冲突时返回未知。声音身份可独立识别；仅人脸的语音归属需要同步视听目标证据。文字默认使用新鲜的人脸结果，也可显式选择已保存的交流身份；该选择不授予访问权限。

声纹、人脸特征与缩略图保留在本机。当前文件为本地明文；使用云端语言模型时，相关对话与记忆文本会发送给所选服务。不要把生物相似度当作活体检测或安全认证。

本功能复用既有托管任务 API，不增加 C++、原生桥、私有 ABI 或自定义导出。既有原生推理检查不代表官方 C++ API 的直接 C# ABI 已获支持。

## 调研与模型选择（2026-11-18）

[Mem0](https://arxiv.org/abs/2504.19413) 的提取、整合与召回机制支持将长期信息从无限增长的完整聊天窗口中分离；本实现采用后台增量总结与有界召回。[Memora](https://arxiv.org/abs/2604.20006) 指出长期对话中对过时信息的依赖问题，因此测试覆盖更正输入、遗忘、晚到结果与下一轮上下文失效。这里没有宣称复现论文分数或完整算法。

公开的 [Qwen3-Embedding-0.6B-MNN](https://huggingface.co/taobao-mnn/Qwen3-Embedding-0.6B-MNN/blob/main/README.md) 提供 MNN 量化导出，并给出 [ModelScope 仓库](https://www.modelscope.cn/taobao-mnn/Qwen3-Embedding-0.6B-MNN)。包已有 `MNNEmbedding` 与 `MNNReranker`，适合后续长档案检索；当前画像总结与按人员精确召回不需要额外 embedding 模型。本次不重复下载、转换、发布或注册新的模型，不把原始训练仓库登记为 MNN 安装源。

实测环境：macOS Unity 2021.3，既有 `MNNConversationLocalProviders` 路线，Qwen3.5-4B CPU，实际双轮输出先记住乌龙茶与周末跑步，随后把偏好更正为白茶并保留周末跑步，文件重载一致。Qwen3-0.6B 同一输入遗漏事实，未通过质量门槛；不据此把任意小模型标记为合格。详细字面输出与命令保存在工程 `TestArtifacts~/PeopleMemory20261118`。

当前交付包含本地文件、隔离召回和增量画像；没有向量索引、知识图谱、跨设备同步、完整无限历史存档或自动事实验证。增加这些能力时应继续复用现有模型注册与安装流程，独立验证模型质量与设备预算。
