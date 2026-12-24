using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeOwnedFileTabReopen()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string ownerProject = "verified-file-owner";
        const string peerProject = "unrelated-file-owner";
        const int targetLine = 18;
        const string marker = "const nativeReopenMarker = 18;";
        const string decoy = "const anotherWorkspace = false;";
        const string originalDraft = "Keep the file owner's draft.";
        const string peerDraft = "Keep the distinct owner's draft.";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root;
        var firstCheckout = root.CreateSubdirectory("working");
        var secondCheckout = root.CreateSubdirectory("separate");
        var target = Path.Combine(firstCheckout.CreateSubdirectory("src").FullName, "app.ts");
        var foreign = Path.Combine(secondCheckout.CreateSubdirectory("src").FullName, "app.ts");
        File.WriteAllLines(target, Enumerable.Range(1, 80).Select(line => line == targetLine ? marker :
            $"// Ordinary owned source line {line:D2}"));
        File.WriteAllLines(foreign, Enumerable.Range(1, 80).Select(line => line == targetLine ? decoy :
            $"// Same relative path in another project {line:D2}"));
        var initial = File.ReadAllBytes(target);
        var unrelated = File.ReadAllBytes(foreign);
        var database = Path.Combine(root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(database);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + ownerProject, firstCheckout.FullName);
        store.WriteSetting("project.location:" + peerProject, secondCheckout.FullName);
        var owner = store.CreateThread(ownerProject, "Fixture owner project", "Original file owner", Selection);
        var peer = store.CreateThread(peerProject, "Fixture peer project", "Wrong file owner", Selection);
        var ownerTurn = store.AppendTurn(owner.ThreadId, "Original conversation", "Fixture answer", Selection);
        var peerTurn = store.AppendTurn(peer.ThreadId, "Different conversation", "Different fixture answer", Selection);
        store.WriteComposerDraft(owner.ThreadId, originalDraft);
        store.WriteComposerDraft(peer.ThreadId, peerDraft);
        var workspace = new MainWindowViewModel(store)
        {
            ActiveThread = store.GetThread(owner.ThreadId), IsRightPanelOpen = true, IsSidebarOpen = true
        };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        var sidebar = new WorkspaceSidebar { DataContext = workspace };
        var panel = new RightPanelTabs { DataContext = workspace };
        var originalChip = new InlineFileChip { File = new InlineFileReference("app.ts", target, "L18", "", "TS") };
        var chips = new StackPanel { Children = { originalChip } };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), ColumnDefinitions = new ColumnDefinitions("280,*") };
        Grid.SetRowSpan(sidebar, 2);
        Grid.SetColumn(chips, 1);
        Grid.SetRow(panel, 1); Grid.SetColumn(panel, 1);
        layout.Children.Add(sidebar); layout.Children.Add(chips); layout.Children.Add(panel);
        var window = new Window { DataContext = workspace, Content = layout, Width = 930, Height = 540 };
        try
        {
            window.Show(); window.Activate();
            workspace.SelectInspectorTabCommand.Execute("Files");
            WaitFor(() => window.IsActive && workspace.IsFileTreeVisible && Row(peer.ThreadId) is { Bounds.Width: > 0 } &&
                originalChip.Content is Button { Bounds.Width: > 0 },
                "the actual Files panel, source link and two durable owner rows are mounted");
            Require(originalChip.Content is Button pointer && Hit(window, pointer),
                "the actual source chip owns its pointer hit");
            Click(window, (Button)originalChip.Content!);
            WaitFor(Centered, "actual source click opens src/app.ts and centers its exact original line 18");
            var firstProjection = Projection();
            CloseActualFile();
            Require(workspace.IsFileTreeVisible && workspace.ActiveInspectorFile is null && workspace.OpenFiles.Count == 0 && Intact(),
                "the real context close removes only the sole owned source and preserves both stored conversations and files");
            Console.WriteLine("Native file reopen preflight: verified src/app.ts line 18 centered and actual Close file menu removed its sole tab.");
            var reopen = ReopenButton();
            Require(reopen is { } && Hit(window, reopen),
                "W1199 red: Files tree must offer reopening the just-closed verified source");
            Click(window, reopen!);
            WaitFor(() => Centered() && Projection() != firstProjection && Intact(),
                "actual reopen restores the same active source and emits a new real line-18 reveal without touching either file");
            Require(workspace.OpenFiles.Count == 1 && ReopenButton() is null,
                "restoring the source consumes just its file history and does not leave a duplicate Files tab");

            CloseActualFile();
            WaitFor(() => ReopenButton() is { } next && Hit(window, next),
                "a second actual close exposes a distinct owned reopen opportunity");
            var stale = ReopenButton()!;
            var staleCommand = stale.Command;
            Require(stale.IsEffectivelyEnabled && staleCommand is not null, "the actual button carries the real current reopen command");
            Click(window, Row(peer.ThreadId)!);
            WaitFor(() => workspace.ActiveThread?.ThreadId == peer.ThreadId && workspace.ComposerText == peerDraft &&
                workspace.ActiveInspectorFile is null && workspace.OpenFiles.Count == 0 && ReopenButton() is null,
                "the actual sidebar transition to a different workspace invalidates the original file receipt");
            // The stale callback simulates an already captured queued route,
            // not a user click on an invisible or detached control.
            staleCommand!.Execute(null);
            Pump(200);
            Require(workspace.ActiveThread?.ThreadId == peer.ThreadId && workspace.ActiveInspectorFile is null &&
                workspace.OpenFiles.Count == 0 && ReopenButton() is null && Intact(),
                "the cached old route cannot open either original or same-relative-path peer source");
            Click(window, Row(owner.ThreadId)!);
            WaitFor(() => workspace.ActiveThread?.ThreadId == owner.ThreadId && workspace.ComposerText == originalDraft,
                "the original conversation can be revisited through the actual sidebar");
            Require(workspace.ActiveInspectorFile is null && workspace.OpenFiles.Count == 0 &&
                ReopenButton() is null && Intact(), "the stale receipt does not revive after an ownership round trip");
            var neighbor = Path.Combine(Path.GetDirectoryName(target)!, "neighbor.ts");
            const string neighborText = "const independentOtherTab = true;\n";
            File.WriteAllText(neighbor, neighborText);
            var neighborChip = new InlineFileChip
            {
                File = new InlineFileReference("neighbor.ts", neighbor, "L1", "", "TS")
            };
            chips.Children.Add(neighborChip);
            WaitFor(() => originalChip.Content is Button original && Hit(window, original) &&
                neighborChip.Content is Button other && Hit(window, other), "both same-owner source chips are physically mounted");
            Click(window, (Button)originalChip.Content!);
            WaitFor(Centered, "the known original source opens again after revisiting its owner");
            CloseActualFile();
            WaitFor(() => ReopenButton() is { } available && Hit(window, available),
                "the recorded original is initially available before opening another source");
            Click(window, (Button)neighborChip.Content!);
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == neighbor, "a different authorized same-owner source opens");
            var back = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                Avalonia.Automation.AutomationProperties.GetName(button) is "Back to Files" or "返回文件树");
            Require(Hit(window, back), "the actual Files back button owns its pointer target");
            Click(window, back);
            WaitFor(() => workspace.IsFileTreeVisible && ReopenButton() is null,
                "opening a different file retires the obsolete reopen button even after returning to the tree");
            Require(File.ReadAllText(neighbor) == neighborText && Intact(), "retiring the obsolete action does not edit either source");
            Console.WriteLine("Native file reopen accepted: real line-18 restoration and cross-owner stale route rejection.");

            void CloseActualFile()
            {
                var file = panel.GetVisualDescendants().OfType<Button>().Single(x =>
                    x.IsEffectivelyVisible && x.Classes.Contains("inspector-file-tab") &&
                    x.Tag is InlineFileReference reference && reference.FullPath == target);
                Require(Hit(window, file), "the exact source tab owns its right-pointer target");
                var point = Center(file, window);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                WaitFor(() => file.ContextMenu?.IsOpen == true, "the actual source tab opens its real Close file menu");
                var close = file.ContextMenu!.Items.OfType<MenuItem>().Single(row =>
                    row.IsEffectivelyVisible && row.IsEffectivelyEnabled && row.Header is "Close file" or "关闭文件");
                var host = TopLevel.GetTopLevel(close) ?? throw new InvalidOperationException("The menu was not actually hosted.");
                WaitFor(() => close.Bounds.Width > 0 && close.Bounds.Height > 0 && Hit(host, close),
                    "the real Close file menu item owns the physical popup hit");
                var at = Center(close, host);
                host.MouseMove(at);
                host.MouseDown(at, MouseButton.Left);
                host.MouseUp(at, MouseButton.Left);
                WaitFor(() => file.ContextMenu?.IsOpen == false && workspace.ActiveInspectorFile is null &&
                    workspace.OpenFiles.Count == 0 && workspace.IsFileTreeVisible, "closing the real tab leaves its mounted Files tree");
            }

            int Projection() => (int)typeof(InspectorFileLine).GetProperty("SourceRevision", hidden)!
                .GetValue(workspace.InspectorFileLines[targetLine - 1])!;

            bool Centered()
            {
                if (!workspace.IsFileViewerVisible || workspace.ActiveInspectorFile is not { LineRange: "L18" } opened ||
                    opened.FullPath != target || workspace.OpenFiles.Count != 1 ||
                    workspace.InspectorFileLines.Count < targetLine ||
                    workspace.InspectorFileLines[targetLine - 1] is not
                        { Number: targetLine, IsTarget: true, Text: marker } exact) return false;
                var visible = panel.FindControl<ItemsControl>("FileLines")!;
                var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
                if (visible.ContainerFromIndex(targetLine - 1) is not Control row ||
                    row.DataContext is not InspectorFileLine projected || projected != exact ||
                    !row.IsEffectivelyVisible || row.Bounds.Height <= 0 ||
                    visible.GetVisualAncestors().OfType<ScrollContentPresenter>()
                        .FirstOrDefault(p => ReferenceEquals(p.TemplatedParent, viewport)) is not { } presenter ||
                    presenter.Bounds.Height <= 100 ||
                    row.TranslatePoint(new Point(0, row.Bounds.Height / 2), presenter) is not { } point) return false;
                return viewport.Offset.Y > 0 && viewport.Extent.Height > viewport.Viewport.Height + 100 &&
                    Math.Abs(point.Y - presenter.Bounds.Height / 2) <= 3;
            }

            Button? ReopenButton() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(x =>
                x.Name == "ReopenClosedOwnedFileTabButton" && x.IsEffectivelyVisible && x.IsEffectivelyEnabled &&
                x.Bounds.Width > 0 && x.Bounds.Height > 0);
            Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(x =>
                x.IsEffectivelyVisible && x.Classes.Contains("threadRow") &&
                x.DataContext is ThreadRow data && data.Thread.ThreadId == id);
            bool Intact() => File.ReadAllBytes(target).AsSpan().SequenceEqual(initial) &&
                File.ReadAllBytes(foreign).AsSpan().SequenceEqual(unrelated) &&
                reader.ReadComposerDraft(owner.ThreadId) == originalDraft && reader.ReadComposerDraft(peer.ThreadId) == peerDraft &&
                reader.GetThread(owner.ThreadId)?.Turns.SingleOrDefault()?.TurnId == ownerTurn.TurnId &&
                reader.GetThread(peer.ThreadId)?.Turns.SingleOrDefault()?.TurnId == peerTurn.TurnId &&
                reader.ReadComposerQueue().Count == 0;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
        }

        static Point Center(Control control, TopLevel owner) =>
            control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), owner)
            ?? throw new InvalidOperationException("The source action has no physical host.");
        static bool Hit(TopLevel host, Control element) => element.IsEffectivelyVisible &&
            element.Bounds is { Width: > 0, Height: > 0 } &&
            ReferenceEquals(TopLevel.GetTopLevel(element), host) &&
            element.TranslatePoint(new Point(element.Bounds.Width / 2, element.Bounds.Height / 2), host) is { } point &&
            host.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, element) || element.IsVisualAncestorOf(hit));
    }
}
