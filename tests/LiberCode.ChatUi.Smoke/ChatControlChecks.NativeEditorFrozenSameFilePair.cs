using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ChatMarkdown.browser.test.tsx:941. The native counterpart keeps
    // exact recorded editor locations as owned Inspector citations, and never
    // dispatches an external editor protocol or authorizes an unlisted file.
    internal static void NativeFrozenEditorSameFilePair()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-editor-same-file", draft = "Keep this separate draft.";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("repo").FullName;
        var file = Path.Combine(root, "file.md");
        var text = string.Join('\n', Enumerable.Range(1, 12).Select(i => $"Line {i:D2} frozen local source")) + "\n";
        File.WriteAllText(file, text);
        var bytes = File.ReadAllBytes(file);
        var authored = new Uri(file).AbsolutePath;
        var cursor = $"cursor://file{authored}:3";
        var vscode = $"vscode://file{authored}:3:7";
        var reply = $"[file.md line 3]({cursor}) and [same]({vscode})\n\n" +
            $"[prompt](cursor://anysphere.cursor-deeplink/prompt?text=hi) [user](cursor://me@file{authored}) [unknown](foo://file{authored})";
        var db = Path.Combine(fixture.Root.FullName, "workspace.db");
        using var store = new SqliteOrchestrationEngine(db);
        store.WriteSettings([("project.location:" + project, root), ("providers.enableUpdateChecks", "false"),
            ("providers.configured", "[]")]);
        var thread = store.CreateThread(project, "Fixture", "Exact editor links", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        InlineFileReference[] files = [new("file.md", file, null, "", "MD")];
        var saved = store.AppendTurn(thread.ThreadId, "Show exactly this file", reply, Selection, files: files);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId),
            IsRightPanelOpen = false, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var launches = new List<Uri>();
        var window = new MainWindow { DataContext = vm, Width = 1440, Height = 860 };
        ChatBrowserLink.SetLauncher(window, launches.Add);
        var revealProperty = typeof(MainWindowViewModel).GetProperty("InspectorSourceReveal", hidden)!;
        try
        {
            window.Show(); window.Activate();
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var owner = vm.ActiveTurns.Single(turn => turn.Record.TurnId == saved.TurnId);
            WaitFor(() => window.IsActive && vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft &&
                Body() is { } body && Chips(body).Length == 2 && Chips(body).All(chip =>
                    chip.GetVisualDescendants().OfType<Button>().SingleOrDefault() is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true }),
                "actual selected ordinary local thread mounts two recorded editor file citations and the separate draft");
            var initialBody = Body()!;
            var pair = Chips(initialBody);
            Require(pair[0].File is { LineRange: "L3", Column: null } a && a.FullPath == file &&
                pair[1].File is { LineRange: "L3", Column: 7 } b && b.FullPath == file &&
                TranscriptMarkdown.ParseEditorFileLink(cursor) == new MarkdownFilePosition(file, 3) &&
                TranscriptMarkdown.ParseEditorFileLink(vscode) == new MarkdownFilePosition(file, 3, 7) &&
                pair.All(chip => chip.GetVisualDescendants().OfType<Button>().Single().ContextMenu is null) &&
                initialBody.GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                    (block.Text ?? block.Inlines?.Text ?? "").Contains("prompt user unknown", StringComparison.Ordinal)) &&
                !initialBody.GetVisualDescendants().OfType<Button>().Any(button => button.Classes.Contains("chatWebLink")) &&
                Unchanged() && vm.OpenFiles.Count == 0,
                "frozen same-file editor locations retain their exact native positions, while prompt, userinfo and unknown schemes stay literal");
            Console.WriteLine("native frozen editor pair preflight: actual same recorded local file Cursor L3 and VS Code L3:C7 chips, disallowed schemes literal and no launch.");

            PressOwned(null);
            WaitFor(() => AtLocation(null), "physical Cursor link opens the exact same file at line 3 without a column");
            var first = revealProperty.GetValue(vm)!;
            var seq = Sequence(first);

            PressOwned(7);
            WaitFor(() => AtLocation(7) && revealProperty.GetValue(vm) is { } request && Sequence(request) > seq,
                "physical VS Code same-file link reselects one native source tab at line 3 column 7");
            seq = Sequence(revealProperty.GetValue(vm)!);
            Console.WriteLine("native frozen editor pair reselect: actual Cursor L3 then VS Code L3:C7 use one owned native source tab and a newer reveal.");

            PressOwned(null);
            WaitFor(() => AtLocation(null) && revealProperty.GetValue(vm) is { } request && Sequence(request) > seq,
                "physical Cursor reselect clears the previous column in the same native file tab");
            Require(Unchanged(), "exact source bytes, transcript, draft, queue and external launch counters remain unchanged");
            Console.WriteLine("Native frozen editor file pair accepted: exact recorded local Cursor and VS Code same-file locations, one native tab and cleared old column, rejected schemes literal and no launch.");

            MarkdownBody? Body() => timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(body =>
                body.Name == "SettledAssistantMessage" && body.IsEffectivelyVisible && ReferenceEquals(body.Turn, owner));
            static InlineFileChip[] Chips(MarkdownBody body) => body.GetVisualDescendants().OfType<InlineFileChip>()
                .Where(chip => chip.IsEffectivelyVisible).ToArray();

            void PressOwned(int? column)
            {
                var body = Body() ?? throw new InvalidOperationException("the exact settled native assistant body is not mounted");
                var chip = Chips(body).Single(item => item.File is { FullPath: var path, Column: var actualColumn } && path == file && actualColumn == column);
                var button = chip.GetVisualDescendants().OfType<Button>().Single();
                var point = Center(button, window);
                window.MouseMove(point, RawInputModifiers.None); Pump(35);
                Require(button.IsEffectivelyEnabled && button.IsEffectivelyVisible && window.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "the actual citation owns the physical pointer before its click");
                window.MouseDown(point, Avalonia.Input.MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(point, Avalonia.Input.MouseButton.Left, RawInputModifiers.None);
            }

            bool AtLocation(int? column)
            {
                if (vm.ActiveInspectorFile is not { FullPath: var path, LineRange: "L3" } selected ||
                    path != file || selected.Column != column || vm.OpenFiles.Count != 1 ||
                    !ReferenceEquals(vm.OpenFiles[0], selected) || vm.InspectorOpenFileTabs.Count != 1 ||
                    panel.FindControl<ItemsControl>("InspectorOpenFileTabs") is not { IsEffectivelyVisible: true, ItemCount: 1 } ||
                    vm.InspectorFileLines.Count < 12 ||
                    !vm.InspectorFileLines.Take(12).Select(line => (line.Number, line.Text)).SequenceEqual(
                        Enumerable.Range(1, 12).Select(index => (index, $"Line {index:D2} frozen local source"))) ||
                    vm.InspectorFileLines[2] is not { IsTarget: true, Number: 3 } expected ||
                    vm.InspectorFileLines.Count(line => line.IsTarget) != 1 ||
                    panel.FindControl<ItemsControl>("FileLines") is not { IsEffectivelyVisible: true } lines ||
                    lines.ContainerFromIndex(2) is not Control { IsEffectivelyVisible: true } target ||
                    target.DataContext is not InspectorFileLine actual || actual != expected ||
                    revealProperty.GetValue(vm) is not { } request ||
                    !ReferenceEquals(request.GetType().GetProperty("File")!.GetValue(request), selected)) return false;
                var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
                return viewport.IsEffectivelyVisible && target.TranslatePoint(default, viewport) is { } offset &&
                    offset.Y >= 0 && offset.Y + target.Bounds.Height <= viewport.Bounds.Height && Unchanged();
            }

            static int Sequence(object request) => (int)request.GetType().GetProperty("Sequence")!.GetValue(request)!;
            bool Unchanged() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft &&
                observer.ReadComposerDraft(thread.ThreadId) == draft && observer.ReadComposerQueue().Count == 0 &&
                observer.GetThread(thread.ThreadId)!.Turns is { Count: 1 } turns &&
                turns[0].TurnId == saved.TurnId && turns[0].AssistantMarkdown == reply &&
                File.ReadAllBytes(file).SequenceEqual(bytes) && launches.Count == 0 && vm.SendPromptCommand.ExecutionTask is null;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
