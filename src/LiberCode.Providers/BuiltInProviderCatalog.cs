using LiberCode.Contracts;

namespace LiberCode.Providers;

public interface IProviderDriver
{
    ProviderDriverKind Kind { get; }
    string DisplayName { get; }
    Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default);
}

public static class BuiltInProviderCatalog
{
    public static IReadOnlyList<ProviderInstanceInfo> GetDefaultInstances() =>
    [
        new(
            InstanceId: "antigravity",
            Driver: ProviderDriverKind.Antigravity,
            DisplayName: "Antigravity",
            Subtitle: "Google ACP",
            IsAvailable: true,
            IsAuthenticated: true,
            Models:
            [
                new("gemini-4-neon", "Gemini 4 Neon", ProviderDriverKind.Antigravity, ["Low", "Medium", "High", "Extra"], "Medium"),
                new("gemini-4-carbon", "Gemini 4 Carbon", ProviderDriverKind.Antigravity, ["Low", "Medium", "High", "Extra"], "Medium"),
                new("gemini-4-argon", "Gemini 4 Argon", ProviderDriverKind.Antigravity, ["Low", "Medium", "High"], "High"),
                new("gemini-3.8-flash", "Gemini 3.8 Flash", ProviderDriverKind.Antigravity, ["Low", "Medium", "High"], "Medium", SupportsFastMode: true)
            ]),
        new(
            InstanceId: "codex",
            Driver: ProviderDriverKind.Codex,
            DisplayName: "Codex",
            Subtitle: "OpenAI App Server",
            IsAvailable: true,
            IsAuthenticated: true,
            Models:
            [
                new("gpt-6.2-sol", "GPT-6.2 Sol", ProviderDriverKind.Codex, ["Low", "Medium", "High", "XHigh", "Max"], "High", SupportsFastMode: true),
                new("gpt-6.2-astra", "GPT-6.2 Astra", ProviderDriverKind.Codex, ["Low", "Medium", "High", "Max"], "Medium"),
                new("gpt-6.1-terra", "GPT-6.1 Terra", ProviderDriverKind.Codex, ["Low", "Medium", "High"], "Medium")
            ]),
        new(
            InstanceId: "claude",
            Driver: ProviderDriverKind.Claude,
            DisplayName: "Claude",
            Subtitle: "Claude Code CLI",
            IsAvailable: true,
            IsAuthenticated: true,
            Models:
            [
                new("claude-opus-4-6", "Claude Opus 4.6", ProviderDriverKind.Claude, ["Low", "Medium", "High", "Max"], "High"),
                new("claude-sonnet-4-6", "Claude Sonnet 4.6", ProviderDriverKind.Claude, ["Low", "Medium", "High"], "Medium", SupportsFastMode: true)
            ]),
        new("cursor", ProviderDriverKind.Cursor, "Cursor", "Cursor Agent", false, false, []),
        new("opencode", ProviderDriverKind.OpenCode, "OpenCode", "OpenCode Server", false, false, []),
        new("grok", ProviderDriverKind.Grok, "Grok", "xAI CLI", false, false, []),
        new("kiro", ProviderDriverKind.Kiro, "Kiro", "AWS Kiro", false, false, []),
        new("fx", ProviderDriverKind.Fx, "Fx", "Fx Driver", false, false, []),
        new("pi", ProviderDriverKind.Pi, "Pi", "Pi Agent", false, false, []),
        new("muse", ProviderDriverKind.Muse, "Muse", "Muse Code", false, false, []),
        new("acp-registry", ProviderDriverKind.AcpRegistry, "ACP Registry", "Custom ACP Agents", true, true, [])
    ];
}
