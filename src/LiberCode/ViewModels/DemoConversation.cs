using LiberCode.Contracts;

namespace LiberCode.ViewModels;

internal static class DemoConversation
{
    public static string Root { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Projects", "LiberCode");

    public static readonly InlineFileReference HistoryFile =
        new("SessionHistoryStore.cs", Path.Combine(Root, "src", "LiberCode.Core", "SessionHistory", "SessionHistoryStore.cs"), "L40–72", "8.6 KB", "C#");

    public static readonly InlineFileReference TestFile =
        new("SessionHistoryStoreTests.cs", Path.Combine(Root, "tests", "LiberCode.Core.Tests", "SessionHistoryStoreTests.cs"), "L38–121", "5.2 KB", "C#");

    public static readonly InlineFileReference[] Files = [HistoryFile, TestFile];

    public static readonly TurnActivityItem[] Activities =
    [
        new("read", ActivityKind.ReadOrSearch, "读取 1 个文件 · 搜索 2 个方法", "检查会话记录的写入与取消路径。", "10:44:36"),
        new("search", ActivityKind.Command, "rg -n \"ReadAsync|WriteAsync\" src/LiberCode.Core/SessionHistory", "查找读取与写入方法。", "10:44:44",
            CommandOutput: "SessionHistoryStore.cs:40: WriteAsync\nSessionHistoryStore.cs:78: ReadAsync"),
        new("reason", ActivityKind.Reasoning, "确定 SQLite 事务边界", "让历史记录和索引共用一笔 SQLite 事务。失败或取消时，读取方仍能看到旧版本。", "10:44:48"),
        new("store", ActivityKind.FileEdit, HistoryFile.FileName, "WriteAsync · 原子写入记录与索引", "10:45:16", 12, 4),
        new("cancel", ActivityKind.Reasoning, "检查取消时的会话读取行为", "提交之前取消时，沿用上一条已提交记录。", "10:45:23"),
        new("test-edit", ActivityKind.FileEdit, TestFile.FileName, "覆盖取消后的读取与重试行为。", "10:45:39", 5, 2),
        new("test", ActivityKind.Command, "dotnet test --filter SessionHistoryStoreTests", "退出码 0", "10:46:01",
            CommandOutput: "Passed!  Failed: 0, Passed: 24, Skipped: 0, Total: 24.\nLiberCode.Core.Tests.dll (net10.0)")
    ];

    public const string Markdown = """
        已在同一个 SQLite 事务中写入记录 ID 与文件状态。
        提交前取消时仍可读取上一次记录。24 项回归测试全部通过。

        ```csharp
        await SaveEntryAsync(entry, tx, ct);
        await tx.CommitAsync(ct);
        ```

        [SessionHistoryStore.cs](SessionHistoryStore.cs) · [SessionHistoryStoreTests.cs](SessionHistoryStoreTests.cs)

        ### 回归测试结果

        会话存储回归测试通过 24 项。以下是与事务和取消行为相关的用例。

        | 用例 | 验证场景 | 结果 | 预期行为 |
        | --- | --- | --- | --- |
        | `AtomicCommit` | 记录与索引一起提交 | 通过 | 记录与索引同时可见 |
        | `CancelBeforeCommit` | 提交前取消写入 | 通过 | 继续读取上一次记录 |
        | `ConcurrentRead` | 事务提交期间并发读取 | 通过 | 只读到已提交数据 |
        | `RetryAfterCancel` | 取消后重试同一请求 | 通过 | 会话记录不会重复 |

        ### 关键结论

        1. 事务边界覆盖记录与索引。
           - 提交后的读取共享同一版本。
           - 提交前取消保留上一条记录。
        2. 相同请求可以安全重试。
        """;
}
