using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeRecordedCommandTail()
    {
        // Replay data only. No process, tool, shell, credentials or real provider.
        const string command = "synthetic";
        const string end = "\nfinal status";
        const string diagnostic = "retained diagnostic ";
        var payload = diagnostic + new string('x', 65_534 - diagnostic.Length - end.Length) + end;
        var source = "discarded prefix" + payload;
        var project = typeof(CodexCliDriver).GetMethod("ProjectNotification", BindingFlags.Static | BindingFlags.NonPublic)!;
        using var body = JsonDocument.Parse($$"""
            {"item":{"type":"commandExecution","id":"recorded","command":"synthetic",
            "aggregatedOutput":"{{JsonEncodedText.Encode(source)}}","exitCode":0} }
            """);
        var evt = (ProviderStreamEvent)project.Invoke(null, ["item/completed", body.RootElement, new HashSet<string>()])!;
        Require(evt is { Activity: ActivityKind.Command, ToolFailed: false, Kind: ProviderStreamEventKind.ToolCallCompleted } &&
            evt.Text == command && evt.Detail is { Length: <= 65_536 } && evt.Detail.StartsWith("…\n", StringComparison.Ordinal) &&
            evt.Detail.EndsWith(end, StringComparison.Ordinal), "recorded command is bounded with the end marker intact");
        var item = new TurnActivityItem("tail", ActivityKind.Command, evt.Text, "", Time,
            CommandOutput: evt.Detail, Lifecycle: TurnActivityLifecycle.Completed);
        var vm = new ChatTurnViewModel(new ChatTurnRecord("command-turn", "Request", "Answer",
            "Fixture", "Offline", "", Time, [item], [], Execution: new(Selection, null, null), WorkLog: MakeWork(0)));
        var work = new TurnWorkLogView { DataContext = vm };
        var window = new Window { Width = 820, Height = 700, Content = new StackPanel { Children = { work } } };
        window.Show();
        try
        {
            Pump(200);
            if (!vm.ShowWorkDetails) Click(window, work.FindControl<Button>("TurnWorkHeader")!, 260);
            var group = work.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                b.IsEffectivelyVisible && b.Classes.Contains("workGroupHeader"));
            if (group?.DataContext is TurnActivityGroupViewModel { IsExpanded: false }) Click(window, group, 250);
            var step = work.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Classes.Contains("workStep"));
            Click(window, step, 250);
            var output = work.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Classes.Contains("workOutput"));
            if (Shown() is not null) Click(window, output, 270);
            Require(Shown() is null && output.IsEffectivelyVisible, "the original command output starts folded");
            Click(window, output, 270);
            var shown = Shown();
            Require(shown is not null && shown == evt.Detail, "opening terminal output shows the same plain-text payload");
            Console.WriteLine($"Command tail: {shown!.Length} UTF-16 units");
            Require(shown == "…\n" + payload, "keep the long diagnostic before the final status instead of dropping the entire row");
            Click(window, output, 270);
            Require(Shown() is null && item.CommandOutput == evt.Detail &&
                body.RootElement.GetProperty("item").GetProperty("aggregatedOutput").GetString() == source,
                "closing the disclosure does not rewrite either source");
            Console.WriteLine("Command tail: original record and folded output intact.");

            string? Shown() => work.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(block =>
                block.IsEffectivelyVisible && block.Text?.EndsWith(end, StringComparison.Ordinal) == true &&
                ShellCommandAppearance.GetSource(block) is null)?.Text;
        }
        finally { window.Close(); }
    }
}
