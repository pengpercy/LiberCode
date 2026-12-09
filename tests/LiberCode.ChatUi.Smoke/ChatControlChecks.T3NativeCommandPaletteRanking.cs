using System.Reflection;
using LiberCode.Core.Orchestration;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen T3 CommandPalette.logic.test.ts:80 and :185; no action is invoked.
    private static void T3NativeCommandPaletteRanking()
    {
        var assembly = typeof(MainWindow).Assembly;
        var itemType = assembly.GetType("LiberCode.Views.WorkspacePaletteItem", throwOnError: true)!;
        var paletteType = assembly.GetType("LiberCode.Views.WorkspaceCommandPalette", throwOnError: true)!;
        var construct = itemType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Single(item => item.GetParameters().Length == 11);
        var label = itemType.GetProperty("Label")!;
        var rank = paletteType.GetMethod("RankItems", BindingFlags.Static | BindingFlags.NonPublic)!;

        var upload = Item("Upload file");
        var thread = Item("Upgrade to pnpm 12", kind: 1);
        Require(Rank("upgrade", upload, thread).SequenceEqual(["Upgrade to pnpm 12"]) &&
            Rank("upl", upload, thread).SequenceEqual(["Upload file"]) &&
            Rank("up", upload, thread).SequenceEqual(["Upload file", "Upgrade to pnpm 12"]) &&
            Rank("pnpm up", upload, thread).SequenceEqual(["Upgrade to pnpm 12"]),
            "native palette groups match the expected actions-versus-threads queries");

        var openPrs = Item("Open pull requests", "pr prs review");
        var project = Item("Project settings");
        Require(Rank("pr", project, openPrs).SequenceEqual(["Open pull requests", "Project settings"]),
            "exact short keyword outranks the action title prefix");
        Require(Rank("pr", project, Item("Open pull requests", "pr prs review", kind: 1)).First() == "Open pull requests",
            "best match controls cross-group order even if only its keyword matches");

        var olderWordStart = Item("Target migration", kind: 1, seconds: 1);
        var newerMidWord = Item("Retarget settings", kind: 1, seconds: 10);
        Require(Rank("target", newerMidWord, olderWordStart).SequenceEqual(["Target migration", "Retarget settings"]),
            "title word-start beats newer mid-word matches");

        Require(Rank("project", Item("Project settings", available: () => false)).Length == 0,
            "ranking still filters unavailable commands without executing them");

        object Item(string title, string aliases = "", int kind = 0, int seconds = 0, Func<bool>? available = null) =>
            construct.Invoke([title, "", aliases, null,
                (Action)(() => throw new InvalidOperationException("Ranking invoked a fixture command.")),
                available, null, kind, DateTimeOffset.UnixEpoch.AddSeconds(seconds), false, false]);

        string[] Rank(string query, params object[] rows)
        {
            var catalog = Array.CreateInstance(itemType, rows.Length);
            for (var i = 0; i < rows.Length; i++) catalog.SetValue(rows[i], i);
            var matches = (Array)rank.Invoke(null, [catalog, new ThreadSearchQuery(query)])!;
            return matches.Cast<object>().Select(match => (string)label.GetValue(match)!).ToArray();
        }
    }
}
