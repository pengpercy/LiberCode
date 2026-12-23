using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeOpenCodeReadExcerpt()
    {
        const string pathLabel = "/repo/src/main.ts";
        const string wire = "Read file " + pathLabel + ", lines 21-23\r\n21:   const rows = [\r\n22:\r\n23: \t];";
        const string expected = "Read file " + pathLabel + ", lines 21-23\n21:   const rows = [\n22:\n23: \t];";
        var raw = JsonSerializer.SerializeToElement(new
        {
            id = "offline-read-fixture", type = "tool", tool = "read",
            state = new { status = "completed", title = "read", input = new { filePath = pathLabel }, output = wire }
        });
        var original = raw.GetRawText();
        var projector = typeof(ProviderStreamEvent).Assembly.GetType("LiberCode.Providers.OpenCodeServerTurn", throwOnError: true)!
            .GetMethod("ProjectToolActivity", BindingFlags.Static | BindingFlags.NonPublic)!;
        var evt = (ProviderStreamEvent)projector.Invoke(null, [raw])!;
        Require(raw.GetProperty("state").GetProperty("output").GetString() == wire &&
            evt is { Kind: ProviderStreamEventKind.ToolCallCompleted, ActivityId: "offline-read-fixture",
                ToolName: "read", Text: "read", ToolFailed: false, ChangedFiles: null, CommandExitCode: null } &&
            (evt.Activity ?? ToolActivityProjection.Classify(evt.ToolName)) == ActivityKind.ReadOrSearch,
            "exact synthetic completed read reaches the existing actual provider projector");
        var incoming = new TurnActivityItem("read-completed", ActivityKind.ReadOrSearch, "read", "", Time,
            CommandOutput: TimelineToolOutput.RetainTail(evt.Detail), Lifecycle: TurnActivityLifecycle.Completed);
        var items = new List<TurnActivityItem>();
        var projection = new ToolActivityProjection();
        projection.Apply(items, new TurnActivityItem("same-read-row", ActivityKind.ReadOrSearch, "read", "", Time,
            Lifecycle: TurnActivityLifecycle.Running), evt.ActivityId, evt.ToolName, completed: false);
        projection.Apply(items, incoming, evt.ActivityId, evt.ToolName, completed: true);
        Require(items is [{ Id: "same-read-row", Kind: ActivityKind.ReadOrSearch, Lifecycle: TurnActivityLifecycle.Completed }],
            "actual keyed completion retains the exact original native row");
        var bytes = JsonSerializer.Serialize(items[0], LiberCodeJsonContext.Default.TurnActivityItem);
        var restored = JsonSerializer.Deserialize(bytes, LiberCodeJsonContext.Default.TurnActivityItem)!;
        Require(restored.CommandOutput == evt.Detail && restored.ChangedFiles is null && raw.GetRawText() == original,
            "native history roundtrip preserves only the actual inert provider projection");
        var turn = new ChatTurnViewModel(new ChatTurnRecord("offline-read-display", "Local prompt", "Local completed reply",
            "Fixture", "Offline", "", Time, [restored], [], Execution: new(Selection, null, null), WorkLog: MakeWork(0)));
        var work = new TurnWorkLogView { DataContext = turn };
        var window = new Window { Width = 800, Height = 690, Content = new StackPanel { Children = { work } } };
        window.Show(); window.Activate();
        try
        {
            Pump(170);
            if (!turn.ShowWorkDetails) Click(window, work.FindControl<Button>("TurnWorkHeader")!);
            Pump(200);
            var group = work.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader"));
            if (group?.DataContext is TurnActivityGroupViewModel { IsExpanded: false }) Click(window, group, 180);
            bool Owned(Control control) => control.IsEffectivelyVisible && control.Bounds.Height > 0 &&
                control.DataContext is TurnActivityViewModel { Item.Id: "same-read-row", Item.Title: "read",
                    Item.Kind: ActivityKind.ReadOrSearch, Item.Lifecycle: TurnActivityLifecycle.Completed };
            Button? Step() => work.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.Classes.Contains("workStep") && Owned(button));
            Border? StaticRow() => work.GetVisualDescendants().OfType<Border>()
                .SingleOrDefault(border => border.Classes.Contains("workStatic") && Owned(border));
            WaitFor(() => Step() is not null || StaticRow() is not null, "the exact completed read row mounts in the actual native work log");
            Console.WriteLine("native OpenCode read UI preflight: exact offline completed read title and owned native row mounted, no tool or file access");
            if (evt.Detail is null && Step() is null && StaticRow() is not null)
                Console.WriteLine("native OpenCode read UI old outcome: native completed read is static and has no received excerpt disclosure");
            Require(Step() is not null,
                "native OpenCode read UI red: the completed native read row must expose the received excerpt disclosure");
            Click(window, Step()!, 220);
            var show = work.GetVisualDescendants().OfType<Button>().Single(x => x.IsEffectivelyVisible && x.Classes.Contains("workOutput"));
            bool ExactOutputVisible() => work.GetVisualDescendants().OfType<FindTextBlock>().Any(x =>
                x.IsEffectivelyVisible && x.Bounds.Height > 0 && x.Text == expected);
            Require(show.DataContext is TurnActivityViewModel { Item.Id: "same-read-row", IsOutputExpanded: true },
                "the actual completed read output disclosure starts expanded for its owning row");
            WaitFor(ExactOutputVisible, "actual native read initially mounts exact numbered text and original indentation");
            Click(window, show);
            WaitFor(() => show.DataContext is TurnActivityViewModel { Item.Id: "same-read-row", IsOutputExpanded: false } &&
                !ExactOutputVisible(), "physical native read output disclosure closes the exact text");
            Click(window, show);
            WaitFor(() => show.DataContext is TurnActivityViewModel { Item.Id: "same-read-row", IsOutputExpanded: true } &&
                ExactOutputVisible(), "actual native read output mounts exact numbered text and original indentation");
            Require(!work.GetVisualDescendants().OfType<InlineFileChip>().Any(chip => chip.IsEffectivelyVisible) &&
                raw.GetRawText() == original && evt.Detail == expected,
                "provider-reported file label is inert and cannot authorize navigation or change original frame");
            Console.WriteLine("native OpenCode read UI accepted: actual expandable completed read displays exact inert numbered excerpt without file navigation");
        }
        finally { window.Close(); }
    }
}
