namespace LiberCode.Core.Composer;

public sealed record RecommendedComposerPrompt(string Id, string LabelKey, string BodyKey);

/// <summary>Curated local templates. Offers require no provider request or access to conversation data.</summary>
public static class RecommendedComposerPrompts
{
    public static IReadOnlyList<RecommendedComposerPrompt> All { get; } = Array.AsReadOnly(new RecommendedComposerPrompt[]
    {
        new("summarize", "总结当前工作", "请总结当前进展、已做的决定和仍待处理的问题。"),
        new("review", "审查当前改动", "请审查当前改动，优先指出可能的错误、回归风险和缺失的测试。不要修改文件。"),
        new("plan", "规划下一步", "请列出接下来最值得做的三步，说明每一步的原因和验收标准。先不要执行。"),
    });
}
