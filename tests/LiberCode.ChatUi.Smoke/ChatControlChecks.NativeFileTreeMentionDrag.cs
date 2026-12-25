using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFileTreeMentionDrag(bool inspectSource = false)
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-native-file-tree-mention-drag-");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var markdown = inspectSource ? "[README.md](README.md)" : "[index.md](docs/index.md)";
        const string draft = "Read";
        var docs = fixture.CreateSubdirectory("docs");
        File.WriteAllText(Path.Combine(docs.FullName, "index.md"), "# Fixture");
        var readme = Path.Combine(fixture.FullName, "README.md");
        if (inspectSource) File.WriteAllText(readme, "# README");
        var db = Path.Combine(fixture.FullName, "workspace.sqlite");
        MainWindowViewModel? vm = null;
        Window? window = null;
        TaskCompletionSource<DragDropEffects>? dragged = null;
        try
        {
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:fixture-file-mention", fixture.FullName);
            var a = store.CreateThread("fixture-file-mention", "Fixture", "Mention A", Selection);
            var b = store.CreateThread("fixture-file-mention", "Fixture", "Mention B", Selection);
            store.WriteComposerDraft(a.ThreadId, draft);
            var workspace = vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(a.ThreadId) };
            var files = new RightPanelTabs { DataContext = workspace };
            var composer = new Composer { DataContext = workspace };
            var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,450") };
            Grid.SetColumn(files, 1);
            layout.Children.Add(composer);
            layout.Children.Add(files);
            window = new Window { Width = 1180, Height = 630, Content = layout };
            var control = typeof(RightPanelTabs).GetProperty("FileMentionDragTransport", hidden);
            var sourceFormat = DataFormat.CreateStringApplicationFormat("libercode-composer-file-mention");
            var contextFormat = DataFormat.CreateStringApplicationFormat("libercode-composer-file-mention-grant");
            IDataTransfer? sent = null;
            var starts = 0;
            Point last = default;
            Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>> transport = (_, data, effects) =>
            {
                Require(effects == DragDropEffects.Move, "the native tree advertises the move affordance without moving a file");
                starts++;
                sent = data;
                dragged = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return dragged.Task;
            };
            control?.SetValue(files, transport);
            window.Show();
            Pump(170);
            var input = composer.FindControl<Border>("InputCard")!;
            workspace.SelectInspectorTabCommand.Execute("Files");
            Await(() => Row("docs") is not null, "the real Files inspector shows its actual docs directory");
            Click(window, Row("docs")!);
            Await(() => Row("docs/index.md") is not null, "the real expanded directory has an index file row");
            var source = Row(inspectSource ? "README.md" : "docs/index.md")!;
            if (!inspectSource)
            {
                var actualFile = Path.Combine(docs.FullName, "index.md");
                var clipboard = window.Clipboard!;
                const string priorClipboard = "Unrelated clipboard content before Files copy";
                clipboard.SetTextAsync(priorClipboard).GetAwaiter().GetResult();
                var attempted = new List<string>();
                files.InspectorClipboardWriter = text =>
                {
                    attempted.Add(text);
                    return Task.FromResult(false);
                };
                try
                {
                    ActivateCopyPath();
                    Await(() => files.FindControl<TextBlock>("FileTreeCopyPathFeedback") is
                        { IsEffectivelyVisible: true, Text: "无法复制文件路径。" or "Could not copy the file path." },
                        "native Files copy path clipboard failure red: the actual Files tree reports the unsuccessful clipboard write");
                    Require(attempted.SequenceEqual([actualFile]) && clipboard.TryGetTextAsync().GetAwaiter().GetResult() == priorClipboard,
                        "the platform refusal receives the single exact literal path without overwriting existing clipboard text");
                }
                finally { files.InspectorClipboardWriter = null; }
                ActivateCopyPath();
                Await(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == actualFile &&
                    files.FindControl<TextBlock>("FileTreeCopyPathFeedback") is { IsEffectivelyVisible: false },
                    "copying the same real file again writes its full literal to the native clipboard and clears the failed feedback");
                Require(workspace.IsFileTreeVisible && workspace.ActiveInspectorFile is null && workspace.OpenFiles.Count == 0 &&
                    workspace.ComposerText == draft && store.ReadComposerDraft(a.ThreadId) == draft &&
                    store.GetThread(a.ThreadId)!.Turns.Count == 0 && store.ReadComposerQueue().Count == 0 &&
                    File.ReadAllText(actualFile) == "# Fixture",
                    "copying a path opens no file, does not edit the checkout, and does not write the conversation or queue");
                source = Row("docs/index.md")!;
            }
            BeginDrag(source);
            Await(() => sent is not null, "dragging a visible native Files row emits the typed Composer mention payload");
            var current = sent!;
            Require(current.TryGetValue(sourceFormat) == markdown && current.TryGetValue(contextFormat) is { Length: > 0 } &&
                Active() && starts == 1 && !current.Formats.Contains(DataFormat.File) && !current.Formats.Contains(DataFormat.Text),
                "the exact private T3 mention is advertised with an active owner and no public text/file fallback");
            if (inspectSource)
            {
                // The real pointer drag remains in progress until the platform transport finishes.
                var highlighted = source.Classes.Contains("selected") && !Row("docs")!.Classes.Contains("selected");
                Release();
                Click(window, source);
                Require(highlighted && Active() && source.Classes.Contains("selected") && workspace.IsFileTreeVisible &&
                    workspace.ActiveInspectorFile is null && workspace.OpenFiles.Count == 0,
                    "a dragged Files row is selected without activating its preview during the pending drag");
                dragged!.TrySetResult(DragDropEffects.None);
                Await(() => !Active() && !source.Classes.Contains("selected") && Row("docs")?.Classes.Contains("selected") == true,
                    "cancel releases the drag selection and restores the original folder");
                Require(workspace.ComposerText == draft && workspace.Attachments.Count == 0 && workspace.ActiveInspectorFile is null,
                    "cancelling the mention opens nothing and leaves the draft unchanged");
                for (var visit = 1; visit <= 2; visit++)
                {
                    Click(window, Row("README.md")!);
                    Await(() => workspace.IsFileViewerVisible && workspace.ActiveInspectorFile?.FullPath == readme &&
                        workspace.OpenFiles.Count == 1, "a normal click after drag opens exactly the selected file, even on reentry");
                    var back = files.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.BackToInspectorFileTreeCommand));
                    Click(window, back);
                    Await(() => workspace.IsFileTreeVisible && Row("README.md")?.Classes.Contains("selected") == true,
                        "returning to Files preserves a normal selection");
                }
                Require(starts == 1 && workspace.ComposerText == draft && File.ReadAllText(readme) == "# README" &&
                    store.GetThread(a.ThreadId)!.Turns.Count == 0, "two normal opens did not start a second drag, mutate, or submit");
                Console.WriteLine("Native README.md: drag selected without opening, cancel restored selection, two real opens.");
                return;
            }
            var over = Dispatch(DragDrop.DragOverEvent, current);
            Require(over.Handled && over.DragEffects == DragDropEffects.Move, "the actual Composer claims the owned mention drag");
            var accepted = Dispatch(DragDrop.DropEvent, current);
            Require(accepted.Handled, "the actual Composer consumes the single typed drop rather than importing a file");
            var replay = Dispatch(DragDrop.DropEvent, current);
            Require(replay.DragEffects == DragDropEffects.None && source.Classes.Contains("selected"),
                "the grant is consumed once, but visual drag ownership lasts until platform completion");
            dragged!.TrySetResult(DragDropEffects.Move);
            Release();
            Await(() => composer.FindControl<TextBox>("MessageInput")?.Text == "Read " + markdown + " " && !Active(),
                "the real Composer appends one literal Markdown file link and ends the drag");
            _ = Dispatch(DragDrop.DropEvent, current);
            Pump(120);
            Require(workspace.ComposerText == "Read " + markdown + " " && workspace.Attachments.Count == 0 && File.Exists(Path.Combine(docs.FullName, "index.md")),
                "replaying the transfer does not insert twice, attach, move or remove the underlying file");

            // An untyped external drop is not turned into an owned mention.
            var external = new DataTransfer();
            external.Add(DataTransferItem.Create(DataFormat.Text, markdown));
            _ = Dispatch(DragDrop.DropEvent, external);
            Pump(100);
            Require(workspace.ComposerText == "Read " + markdown + " ", "external text is not accepted as the private drag");
            sent = null;
            BeginDrag(Row("docs/index.md")!);
            Await(() => sent is not null && Active(), "a fresh owned source drag is active");
            workspace.SelectThreadCommand.Execute(b);
            Await(() => workspace.ActiveThread?.ThreadId == b.ThreadId, "the user changes owner during the drag");
            _ = Dispatch(DragDrop.DropEvent, sent!);
            dragged!.TrySetResult(DragDropEffects.None);
            Release();
            Pump(120);
            Require(string.IsNullOrEmpty(workspace.ComposerText) && workspace.Attachments.Count == 0 && !Active() &&
                store.GetThread(a.ThreadId)!.Turns.Count == 0 && store.ReadComposerQueue().Count == 0,
                "a stale source visit may not add text or files in another conversation, send, or queue a turn");
            Console.WriteLine("native file tree mention accepted: exact existing private file drag, single append, copy path and stale owner guards");

            void ActivateCopyPath()
            {
                var currentWindow = window!;
                var target = Row("docs/index.md")!;
                var at = PointerTarget(target, currentWindow);
                currentWindow.MouseMove(at);
                currentWindow.MouseDown(at, MouseButton.Right);
                currentWindow.MouseUp(at, MouseButton.Right);
                Await(() => target.ContextMenu is { IsOpen: true },
                    "physical right-click on the mounted Files row opens its actual context menu");
                var menu = target.ContextMenu!;
                // The baseline menu has this localized action but not its new name.
                var copy = menu.Items.OfType<MenuItem>().Single(item =>
                    item.Header is "复制路径" or "Copy Path");
                Require(copy.Tag is FileTreeNode { RelativePath: "docs/index.md" },
                    "the actual Copy Path menu action belongs to the exact visible source file");
                var popup = TopLevel.GetTopLevel(copy) ?? throw new InvalidOperationException("Copy Path has no actual popup host.");
                var position = PointerTarget(copy, popup);
                popup.MouseMove(position);
                popup.MouseDown(position, MouseButton.Left);
                popup.MouseUp(position, MouseButton.Left);
                Await(() => !menu.IsOpen, "the real popup pointer activates Copy Path and dismisses the menu");
            }

            static Point PointerTarget(Control control, TopLevel host)
            {
                Point? owned = null;
                Await(() =>
                {
                    if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled ||
                        control.Bounds is not { Width: > 0, Height: > 0 }) return false;
                    foreach (var x in new[] { .5, .25, .75 })
                    foreach (var y in new[] { .5, .25, .75 })
                    {
                        if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), host) is { } at &&
                            host.InputHitTest(at) is Visual hit && (ReferenceEquals(control, hit) || control.IsVisualAncestorOf(hit)))
                        {
                            owned = at;
                            return true;
                        }
                    }
                    return false;
                }, "the genuine mounted " + control.GetType().Name + " owns a physical pointer target");
                return owned!.Value;
            }

            bool Active() => typeof(MainWindowViewModel).GetProperty("IsFileMentionDragActive")?.GetValue(workspace) is true;
            Button? Row(string path) => files.GetVisualDescendants().OfType<Button>().SingleOrDefault(node =>
                node.IsEffectivelyVisible && node.Classes.Contains("file-tree-row") &&
                node.DataContext is FileTreeNode value && value.RelativePath == path);
            void BeginDrag(Button row)
            {
                var currentWindow = window!;
                var point = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), currentWindow)!.Value;
                currentWindow.MouseMove(point);
                currentWindow.MouseDown(point, MouseButton.Left);
                last = new Point(point.X - 19, point.Y);
                currentWindow.MouseMove(last, RawInputModifiers.LeftMouseButton);
                Pump(130);
            }
            void Release() => window!.MouseUp(last, MouseButton.Left);
            DragEventArgs Dispatch(RoutedEvent<DragEventArgs> routed, IDataTransfer transfer)
            {
                var factory = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Single(item => item.GetParameters().Any(parameter => parameter.ParameterType == typeof(IDataTransfer)));
                var parameters = factory.GetParameters().Select<ParameterInfo, object>(parameter => parameter.ParameterType switch
                {
                    var type when type.IsInstanceOfType(routed) => routed,
                    var type when type.IsInstanceOfType(transfer) => transfer,
                    var type when type == typeof(Point) => new Point(100, 50),
                    var type when type == typeof(KeyModifiers) => KeyModifiers.None,
                    var type when type == typeof(DragDropEffects) => DragDropEffects.Move,
                    var type when type.IsInstanceOfType(input) => input,
                    _ => throw new InvalidOperationException("Unexpected installed Avalonia drag event signature.")
                }).ToArray();
                var delivery = (DragEventArgs)factory.Invoke(parameters);
                input.RaiseEvent(delivery);
                return delivery;
            }
        }
        finally
        {
            dragged?.TrySetResult(DragDropEffects.None);
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            fixture.Delete(recursive: true);
        }
        static void Await(Func<bool> condition, string description)
        {
            for (var elapsed = 0; elapsed < 5000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), description);
        }
    }
}
