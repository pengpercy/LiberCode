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
        new("codex", ProviderDriverKind.Codex, "Codex", "OpenAI App Server", false, false, []),
        new("claude", ProviderDriverKind.Claude, "Claude Code", "Anthropic CLI", false, false, []),
        new("cursor", ProviderDriverKind.Cursor, "Cursor", "Cursor Agent", false, false, []),
        new("grok", ProviderDriverKind.Grok, "Grok", "xAI CLI", false, false, []),
        new("fx", ProviderDriverKind.Fx, "Fx", "Fx Driver", false, false, []),
        new("opencode", ProviderDriverKind.OpenCode, "OpenCode", "OpenCode Server", false, false, []),
        new("antigravity", ProviderDriverKind.Antigravity, "Antigravity", "Google ACP", false, false, []),
        new("kiro", ProviderDriverKind.Kiro, "Kiro", "AWS Kiro", false, false, []),
        new("pi", ProviderDriverKind.Pi, "Pi", "Pi Agent", false, false, []),
        new("muse", ProviderDriverKind.Muse, "Muse", "Muse Code", false, false, []),
        new("acp-registry", ProviderDriverKind.AcpRegistry, "ACP Registry", "Custom ACP Agents", false, false, [])
    ];
}
