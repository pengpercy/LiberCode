using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeStreamedTypeScriptHighlight()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        string[] revisions = ["/* open\ncomment\n", "/* open\ncomment\n*/\nconst x = 1;",
            "const edited = 2;\nconst x = 1;", "const edited = 2;\nconst x = 10;", "const edited = 2;\n",
            "", "\n\n\nconst fresh = true;\n"];
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("highlight-stream", "Fixture", "Live TypeScript", Selection);
        engine.AppendTurn(thread.ThreadId, "Question", "", Selection,
            execution: new(Selection, null, null, Status: ThreadStatus.Running));
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var live = vm.ActiveTurns.Single();
        live.IsLive = true;
        live.StreamingText = "Waiting for source.";
        var timeline = new MessagesTimeline { DataContext = vm };
        var fresh = new MarkdownBody { Width = 430, IsStreamingReply = false };
        var draft = new TextBox { Text = "Unchanged typing focus" };
        DockPanel.SetDock(draft, Dock.Bottom);
        DockPanel.SetDock(fresh, Dock.Right);
        var window = new Window { Width = 1120, Height = 700, Content = new DockPanel { Children = { draft, fresh, timeline } } };
        window.Show();
        window.Activate();
        try
        {
            MarkdownBody? LiveBody() => timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(b =>
                b.Name == "StreamingAssistantMessage" && b.IsEffectivelyVisible && b.IsAttachedToVisualTree());
            WaitFor(() => LiveBody() is { } b && b.SourceText == "Waiting for source." && ReferenceEquals(b.Turn, live),
                "actual live conversation template and exact turn are mounted before testing fences");
            var mounted = LiveBody()!;
            Require(draft.Focus(), "the separate native draft owns keyboard focus before streaming");
            var stats = new List<(int Reused, int Scanned)?>();
            var work = typeof(FindTextBlock).GetProperty("StreamedTypeScriptHighlightWork", hidden);
            for (var i = 0; i < revisions.Length; i++)
            {
                var code = revisions[i];
                var markdown = "```typescript\n" + code + "\n```";
                live.StreamingText = markdown;
                fresh.SourceText = markdown;
                WaitFor(() => ReferenceEquals(LiveBody(), mounted) && mounted.SourceText == markdown &&
                    Code(mounted) is { } streamed && Code(fresh) is { } full && Displayed(streamed) == code && Displayed(full) == code,
                    $"actual mounted streaming and fresh fences retain exact revision {i} including its trailing newline");
                var streamBlock = Code(mounted)!;
                var fullBlock = Code(fresh)!;
                var streamRuns = Runs(streamBlock);
                var fullRuns = Runs(fullBlock);
                Require(ReferenceEquals(mounted.Turn, live) && draft.IsFocused && draft.Text == "Unchanged typing focus" &&
                    streamBlock.ActualThemeVariant == fullBlock.ActualThemeVariant && streamRuns.SequenceEqual(fullRuns),
                    $"actual streaming text/style spans equal the independent full native renderer at revision {i}");
                if (i == 0) Require(fullRuns.Any(r => r.Color is not null && r.Text.Contains("comment", StringComparison.Ordinal)),
                    "fresh native rendering positively colored the multiline comment");
                if (i == 2) Require(fullRuns.Any(r => r.Color is not null && r.Text == "const"),
                    "fresh native rendering positively colored the TypeScript keyword");
                if (i == 5) Require(streamRuns.All(run => run.Color is null), "clear retains no stale colored runs");
                Require(work?.GetValue(fullBlock) is null, "fresh mounted sibling never uses stream checkpoints");
                var observed = work?.GetValue(streamBlock);
                stats.Add(observed is null ? null : (
                    (int)observed.GetType().GetProperty("ReusedCharacters")!.GetValue(observed)!,
                    (int)observed.GetType().GetProperty("ScannedCharacters")!.GetValue(observed)!));
            }
            Require(stats.All(s => s.HasValue), "W1051 red: real mounted TypeScript streaming must expose owned lexer work for each revision.");
            var prefix = "const edited = 2;\n".Length;
            Require(stats[0] == (0, revisions[0].Length) && stats[1] == (0, revisions[1].Length) &&
                stats[2] == (0, revisions[2].Length) && stats[3] == (prefix, revisions[3].Length - prefix) &&
                stats[4] == (prefix, 0) && stats[5] == (0, 0) && stats[6] == (0, revisions[6].Length),
                "actual stream scan work reuses only a verified neutral completed prefix and resets after completed-line edit and clear");
            Require(engine.GetThread(thread.ThreadId)!.Turns.Count == 1 && engine.GetThread(thread.ThreadId)!.Turns[0].UserMessage == "Question",
                "stream comparison never edits the stored turn");
            Console.WriteLine("Native streamed TypeScript: seven exact fresh-style revisions, bounded actual scan reuse and reset.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static FindTextBlock? Code(MarkdownBody b) => b.GetVisualDescendants().OfType<FindTextBlock>()
            .SingleOrDefault(t => t.IsAttachedToVisualTree() && t.IsEffectivelyVisible && t.Classes.Contains("markdownCodeText"));
        static string Displayed(FindTextBlock b) => b.Text ?? b.Inlines?.Text ?? "";
        static (string Text, Color? Color)[] Runs(FindTextBlock b) => b.Inlines?.OfType<Run>().Any() == true ?
            b.Inlines!.OfType<Run>().Select(r => (r.Text ?? "", (r.Foreground as ISolidColorBrush)?.Color)).ToArray() :
            [(b.Text ?? "", null)];
    }
}
