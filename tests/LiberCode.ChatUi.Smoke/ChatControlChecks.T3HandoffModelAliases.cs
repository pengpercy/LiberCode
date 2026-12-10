using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3HandoffModelAliases()
    {
        var create = typeof(HandoffPresentation).GetMethod("Create", BindingFlags.Static | BindingFlags.NonPublic)!;
        var claude = new ModelSelection("claude", ProviderDriverKind.Claude, "fixture-opus-id", "");
        var codex = new ModelSelection("codex", ProviderDriverKind.Codex, "fixture-sol-id", "");
        var grok = new ModelSelection("generic", ProviderDriverKind.OpenCode, "fixture-grok-id", "");
        var numeric = new ModelSelection("codex", ProviderDriverKind.Codex, "fixture-numeric-id", "");
        var missing = new ModelSelection("claude", ProviderDriverKind.Claude, "Claude Raw Fallback", "");
        var explicitAlias = new ModelSelection("codex", ProviderDriverKind.Codex, "fixture-explicit-id", "");
        ProviderInstanceInfo[] catalog =
        [
            new("claude", ProviderDriverKind.Claude, "Claude Code", "", true, true,
                [new(claude.ModelId, "Claude Opus 5.5", ProviderDriverKind.Claude, [], "")]),
            new("codex", ProviderDriverKind.Codex, "Custom fixture", "", true, true,
                [new(codex.ModelId, "GPT-6.1-Sol", ProviderDriverKind.Codex, [], ""),
                 new(numeric.ModelId, "GPT-5.5", ProviderDriverKind.Codex, [], ""),
                 new(explicitAlias.ModelId, "GPT-6.1-Other", ProviderDriverKind.Codex, [], "", ShortName: "Catalog pick")]),
            new("generic", ProviderDriverKind.OpenCode, "OpenCode", "", true, true,
                [new(grok.ModelId, "Grok 4 Pro", ProviderDriverKind.OpenCode, [], "")])
        ];

        var named = Labels(claude, codex);
        Require(named.FromLabel == "Opus 5.5" && named.ToLabel == "6.1 Sol · Custom fixture",
            "handoff presents inferred Claude/Codex aliases and keeps the configured instance label");
        var guarded = Labels(grok, numeric);
        Require(guarded.FromLabel == "Grok 4 Pro" && guarded.ToLabel == "GPT-5.5 · Custom fixture",
            "generic variant words and native bare versions stay fully named");
        var fallback = Labels(missing, explicitAlias);
        Require(fallback.FromLabel == missing.ModelId && fallback.ToLabel == "Catalog pick · Custom fixture" &&
            catalog[1].Models[0].Id == codex.ModelId && catalog[1].Models[0].Label == "GPT-6.1-Sol",
            "raw IDs are never shortened, catalog aliases win, and identity is unmodified");

        HandoffPresentation Labels(ModelSelection from, ModelSelection to) =>
            (HandoffPresentation)create.Invoke(null, [new ConversationHandoffPresentation(from, to, ConversationHandoffState.Completed), catalog])!;
    }
}
