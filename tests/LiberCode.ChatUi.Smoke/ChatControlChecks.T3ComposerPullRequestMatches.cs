using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3NativeComposerPullRequestMatches()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-native-composer-pr-matches-");
        try
        {
            const string repo = "team/repo";
            const string route = "example.invalid/" + repo;
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("one", "One", "PR cache tests", Selection);
            var vm = new MainWindowViewModel(engine, staticPreview: true);
            var registered = vm.Projects.Single(item => item.Id == "one");
            vm.Projects[vm.Projects.IndexOf(registered)] = new("one", "One", "Local", fixture.FullName);
            vm.ActiveThread = thread;
            var remember = typeof(MainWindowViewModel).GetMethod("RememberComposerPullRequests",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 880, Height = 670, Content = composer };

            window.Show();
            try
            {
                Pump(170);
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                Remember(route, Row(1234, 3), Row(123, 1), Row(1230, 2), Row(7, 1, "Fix login"), Row(8, 2, "Fix routing"),
                    Row(123, 4) with { Repository = "foreign/repo", Url = "https://example.invalid/foreign/repo/pull/123" },
                    Row(123, 5) with { Url = "https://another.invalid/team/repo/pull/123" });
                Enter("#123");
                Require(Labels().SequenceEqual(["#123", "#1234", "#1230"]),
                    "native suggestions rank the exact number first, then recent substring matches, excluding foreign repos/hosts");
                Enter("#000123");
                Require(Labels().SequenceEqual(["#123"]), "zero-padded exact number remains visible");
                Enter("#7");
                Accept();
                Enter(vm.ComposerText + "#8");
                Accept();
                var authored = vm.ComposerText;
                Require(authored.Contains("[#7]", StringComparison.Ordinal) && authored.Contains("[#8]", StringComparison.Ordinal),
                    "two PR references were explicitly selected from this repository, not pasted or inferred");
                Remember(route);
                Enter(authored + "#fix");
                Require(Labels().SequenceEqual(["#7", "#8"]), "retained draft links are suggested from existing trusted data before cache refresh");
                Remember(route, Row(9, 5, "Fix monitor"), Row(8, 3, "Fix routing refreshed"));
                Pump(90);
                Require(Labels().SequenceEqual(["#7", "#8", "#9"]) && vm.ComposerSuggestions[1].Detail == "Fix routing refreshed",
                    "cache refresh updates same identity, retains linked priority and never duplicates the reference");
                Enter("");
                Enter(authored + "#fix");
                Require(Labels().SequenceEqual(["#9", "#8"]), "pasting the same URL text does not reacquire linked priority");
                Remember(null, Row(8, 3, "Fix unproven"));
                Pump(90);
                Require(!vm.IsComposerMenuOpen && engine.GetThread(thread.ThreadId)!.Turns.Count == 0 && vm.Attachments.Count == 0,
                    "unproven repository response cannot seed suggestions; this path never sends or attaches");

                void Enter(string text)
                {
                    Require(editor.Focus(), "focus the existing native composer");
                    editor.Text = text;
                    editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = text.Length;
                    Pump(110);
                }

                void Accept()
                {
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    Pump(110);
                }
            }
            finally { window.Close(); }

            string[] Labels() => vm.ComposerSuggestions.Select(row => row.Label).ToArray();
            void Remember(string? verified, params PullRequestDetail[] rows) =>
                remember.Invoke(vm, [fixture.FullName, verified, rows]);
        }
        finally { fixture.Delete(recursive: true); }

        Console.WriteLine("Composer PR ranking: exact/recency order, explicit draft reference priority, refreshed identity, reject foreign scopes.");
    }

    private static PullRequestDetail Row(int number, int day, string title = "Offline PR") =>
        new(number, title, "OPEN", $"https://example.invalid/team/repo/pull/{number}", "team/repo", "feature",
            "main", "fixture", 0, 0, 0, "", new DateTimeOffset(2026, 1, day, 0, 0, 0, TimeSpan.Zero));
}
