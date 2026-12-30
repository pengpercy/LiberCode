using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen DiffPanel.browser.test.tsx:477. Replay a local completed edit, not a provider call.
    internal static void NativeRecordedEditReview()
    {
        Require(OperatingSystem.IsLinux(), "Linux Headless exact native recorded-edit review fixture only");
        const string draft = "my draft";
        const string sentinel = "unchanged recorded edit clipboard";
        var temp = Directory.CreateTempSubdirectory("recorded-review-");
        var repo = temp.CreateSubdirectory("repo");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var root = repo.CreateSubdirectory("apps").CreateSubdirectory("web");
            const string name = "src/a.ts";
            var full = Path.Combine(root.FullName, "src", "a.ts");
            var other = Path.Combine(repo.FullName, "src", "a.ts");
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            Directory.CreateDirectory(Path.GetDirectoryName(other)!);
            File.WriteAllText(full, "baseline\n");
            File.WriteAllText(other, "wrong root\n");
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", Path.Combine(repo.FullName, ".git", "no-hooks"));
            Git("add", "--", ".");
            Git("commit", "-qm", "base");
            File.WriteAllText(full, "actual disk\n");
            var head = Git("rev-parse", "HEAD");
            var index = Git("ls-files", "--stage");
            var patch = Git("diff", "--no-ext-diff", "HEAD");
            var targetBytes = File.ReadAllBytes(full);
            var otherBytes = File.ReadAllBytes(other);
            var targetTime = File.GetLastWriteTimeUtc(full);
            var otherTime = File.GetLastWriteTimeUtc(other);

            var projection = new ToolActivityProjection();
            var activities = new List<TurnActivityItem>();
            var received = Event("completed");
            projection.Apply(activities, new("edit", global::LiberCode.Contracts.ActivityKind.FileEdit, name, received.Text, Time,
                ChangedFiles: received.ChangedFiles), received.ActivityId, received.ToolName, completed: true);
            var database = Path.Combine(temp.FullName, "test.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:fixture", root.FullName);
            var thread = store.CreateThread("fixture", "Fixture", "First", Selection);
            var peer = store.CreateThread("fixture", "Fixture", "Without reference", Selection);
            var sibling = store.CreateThread("fixture", "Fixture", "Other root", Selection);
            store.AppendTurn(thread.ThreadId, "Inspect", "Answer", Selection, activities,
                [new InlineFileReference("a.ts", full, null, "", "TS")], workLog: MakeWork(0));
            store.AppendTurn(peer.ThreadId, "Inspect", "Answer", Selection, activities, workLog: MakeWork(0));
            store.AppendTurn(sibling.ThreadId, "Inspect", "Answer", Selection, activities,
                [new InlineFileReference("a.ts", other, null, "", "TS")], workLog: MakeWork(0));
            store.WriteComposerDraft(thread.ThreadId, draft);
            store.WriteComposerDraft(peer.ThreadId, "untouched peer draft");
            store.WriteComposerDraft(sibling.ThreadId, "untouched other-root draft");
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var threadIds = new[] { thread.ThreadId, peer.ThreadId, sibling.ThreadId };
            var sourceRecords = threadIds.Select(id => Exact(observer.GetThread(id))).ToArray();
            var sourceDrafts = threadIds.Select(observer.ReadComposerDraftWriteGuard).ToArray();
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "inert fixture disables app and background updates before mounting the workspace");
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = vm.Threads.Single(item => item.ThreadId == thread.ThreadId);
            var timeline = new MessagesTimeline { DataContext = vm };
            var panel = new RightPanelTabs { DataContext = vm };
            Grid.SetColumn(panel, 1);
            var window = new Window { Width = 1240, Height = 820, DataContext = vm, Content = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,530"), Children = { timeline, panel }
            } };
            try
            {
                window.Show(); window.Activate(); Pump(160);
                Require(window.IsActive && vm.Providers.Count == 0 && MainOwner(thread.ThreadId) &&
                    vm.ComposerText == draft && Durable(), "exact canonical local owner and all three independently durable source/draft snapshots");
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing inert native clipboard.");
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                vm.SelectInspectorTabCommand.Execute("Diff");
                Wait(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 1, "the nested project has a real Git diff");
                var gitRow = vm.InspectorDiffFiles.Single();
                if (gitRow.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(gitRow);
                vm.ComposerText = draft;
                Require(MainOwner(thread.ThreadId) && Durable() && NoCopy(), "existing collapsed ordinary local Git diff and same original draft");
                var turn = vm.ActiveTurns.Single();
                var open = Step(turn);
                Require(open is not null, "Changes must offer a separate review for the recorded tool edit");
                Press(open!);
                CheckReview(true);
                Require(vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0 && vm.ComposerText == draft &&
                    MainOwner(thread.ThreadId) && Durable() && NoCopy(),
                    "viewing the recorded edit alone does not open a source or disturb the draft");
                var fold = (ToggleButton)Action("RecordedEditDisclosure");
                Press(fold);
                Require(fold.IsChecked == false && Lines().Length == 0 && !gitRow.IsExpanded, "only the recorded comparison folds");
                Press(Action("ReturnToGitDiffButton"));
                Require(vm.IsDiffTab && !gitRow.IsExpanded && ReferenceEquals(vm.InspectorDiffFiles.Single(), gitRow) &&
                    panel.FindControl<ScrollViewer>("InspectorDiffScroll")!.IsEffectivelyVisible,
                    "back returns to the same collapsed Git accordion");
                Press(open!);
                CheckReview(true);
                var former = Action("OpenRecordedEditSourceButton");
                var formerOwner = former.DataContext;
                var before = Navigation();
                Observe(turn, received);
                former.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(120);
                Require(formerOwner is not null && Navigation() == before && Lines().Length == 0 &&
                    vm.OpenFiles.Count == 0 && vm.IsDiffTab, "the identical replacement retires the old title before navigation");
                Press(ReviewButton()!);
                CheckReview(true);
                var revoked = Action("OpenRecordedEditSourceButton");
                Require(!ReferenceEquals(formerOwner, revoked.DataContext),
                    "reopening identical patch text binds a new review, not the prior source action");
                Observe(turn, Event("declined"));
                Pump(100);
                revoked.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(Lines().Length == 0 && vm.OpenFiles.Count == 0, "revoked completion cannot reuse a mounted file action");
                Observe(turn, received);
                Pump(120);
                Press(ReviewButton()!);
                CheckReview(true);
                var source = Action("OpenRecordedEditSourceButton");
                if (OperatingSystem.IsLinux())
                {
                    var saved = full + ".held";
                    File.Move(full, saved);
                    File.CreateSymbolicLink(full, other);
                    try
                    {
                        Press(source);
                        Wait(() => panel.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible &&
                            t.Text is "无法读取当前项目文件" or "Could not read the current project files"),
                            "a link replacing the target fails regular-file validation");
                        Require(vm.IsDiffTab && vm.OpenFiles.Count == 0, "a link cannot borrow permission to read another path");
                    }
                    finally { File.Delete(full); File.Move(saved, full); }
                }
                Require(MainOwner(thread.ThreadId) && ReferenceEquals(Action("OpenRecordedEditSourceButton"), source) &&
                    source.IsEffectivelyEnabled && AutomationProperties.GetName(source) == name &&
                    Lines().Length == 2 && Durable() && NoCopy(),
                    "before the actual title click, exact current local nested reference and recorded-only patch own the mounted control");
                Press(source);
                Wait(() => vm.IsFilesTab && vm.ActiveInspectorFile?.FullPath == full &&
                    vm.InspectorFileText.Contains("actual disk", StringComparison.Ordinal) && MountedSource(),
                    "the exact project file opens and mounts in Files");
                Require(vm.OpenFiles.Single().FullPath == full && !vm.InspectorFileText.Contains("wrong root", StringComparison.Ordinal) &&
                    vm.ComposerText == draft && MainOwner(thread.ThreadId) &&
                    MountedSource() &&
                    Durable() && NoCopy(), "the actual mounted source is the exact nested workspace-relative target, not repository-level lookalike");
                Console.WriteLine("Native recorded edit 477 accepted: exact expanded tool-only src/a.ts patch, physical title opens mounted nested workspace source, independent source/draft/clipboard unchanged.");

                vm.SelectThreadCommand.Execute(peer);
                Wait(() => vm.ActiveThread?.ThreadId == peer.ThreadId, "the peer conversation becomes active");
                Press(Step(vm.ActiveTurns.Single())!);
                CheckReview(false);
                source.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(vm.OpenFiles.Count == 0 && vm.IsDiffTab && MainOwner(peer.ThreadId) &&
                    Durable() && NoCopy(), "a different conversation cannot reuse the old permission");

                vm.SelectThreadCommand.Execute(sibling);
                Wait(() => vm.ActiveThread?.ThreadId == sibling.ThreadId, "the other-root conversation becomes active");
                var wrongRoot = vm.ActiveTurns.Single();
                Require(wrongRoot.Record.ReferencedFiles.Single().FullPath == other,
                    "the turn really holds the repository-level src/a.ts rather than the nested project file");
                Press(Step(wrongRoot)!);
                CheckReview(false);
                var denied = Action("OpenRecordedEditSourceButton");
                before = Navigation();
                denied.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(120);
                Require(Navigation() == before && Lines().Length == 2 && vm.OpenFiles.Count == 0 && vm.IsDiffTab,
                    "a disabled title with a same-name reference under the wrong root cannot start navigation");
                Require(Git("rev-parse", "HEAD") == head &&
                    Git("ls-files", "--stage") == index && Git("diff", "--no-ext-diff", "HEAD") == patch &&
                    !File.Exists(Path.Combine(repo.FullName, ".git", "FETCH_HEAD")) &&
                    store.GetThread(thread.ThreadId)!.Turns.Single().ReferencedFiles.Count == 1 &&
                    store.GetThread(peer.ThreadId)!.Turns.Single().ReferencedFiles.Count == 0 &&
                    store.GetThread(sibling.ThreadId)!.Turns.Single().ReferencedFiles.Single().FullPath == other &&
                    MainOwner(sibling.ThreadId) && Durable() && NoCopy() && vm.Providers.Count == 0,
                    "no Git, source or conversation mutation");
                Console.WriteLine("Recorded edit review: nested path, expanded tool-only rows, explicit source, revocation and missing authority passed.");

                bool MainOwner(string id) => window.IsActive && ReferenceEquals(window.DataContext, vm) &&
                    ReferenceEquals(timeline.DataContext, vm) && ReferenceEquals(panel.DataContext, vm) &&
                    vm.ActiveThread is { } active && active.ThreadId == id &&
                    vm.Threads.Count(item => item.ThreadId == id) == 1 &&
                    ReferenceEquals(vm.Threads.Single(item => item.ThreadId == id), active);
                bool NoCopy() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel;
                bool MountedSource() => panel.FindControl<ItemsControl>("FileLines") is { IsEffectivelyVisible: true } sourceLines &&
                    sourceLines.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                        line.IsEffectivelyVisible && line.Text == "actual disk");

                int Navigation() => (int)typeof(MainWindowViewModel).GetField("_inspectorOpenFileRequest", hidden)!.GetValue(vm)!;
                void Observe(ChatTurnViewModel current, ProviderStreamEvent evt) =>
                    typeof(ChatTurnViewModel).GetMethod("ObserveRecordedEdit", hidden)!.Invoke(current, [projection, evt, root.FullName]);

                Button? Step(ChatTurnViewModel current)
                {
                    Observe(current, received);
                    Pump(280);
                    if (!current.ShowWorkDetails) Press(VisibleWorkHeader(timeline), 330);
                    var item = current.VisibleActivities.Single();
                    var step = timeline.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                        button.Classes.Contains("workStep") && ReferenceEquals(button.DataContext, item));
                    if (!item.ShowActivityDetails) Press(step, 330);
                    Require(item.HasRecordedEdit && item.File is null && item.RecordedEditPatch!.Contains("-before\n+after\n",
                        StringComparison.Ordinal), "a real completed edit has its own patch, not a generic authorized Git reveal");
                    return ReviewButton();
                }
                Button? ReviewButton() => timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.IsEffectivelyVisible && b.Name == "ReviewRecordedEditButton");
                Button Action(string id) => panel.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && b.Name == id);
                Grid[] Lines() => panel.GetVisualDescendants().OfType<Grid>().Where(row =>
                    row.IsEffectivelyVisible && row.Name == "RecordedEditLine").ToArray();
                void CheckReview(bool granted)
                {
                    Wait(() => vm.IsDiffTab && Lines().Length == 2, "a single edit is visible instead of an aggregate Git diff");
                    var toggle = (ToggleButton)Action("RecordedEditDisclosure");
                    var title = Action("OpenRecordedEditSourceButton");
                    Require(toggle.IsChecked == true && (AutomationProperties.GetName(toggle) is "收起 src/a.ts" or "Collapse src/a.ts") &&
                        AutomationProperties.GetName(title) == name && title.IsEffectivelyEnabled == granted &&
                        Lines().Select(row => row.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text)
                            .SequenceEqual(["before", "after"]) &&
                        !panel.FindControl<ScrollViewer>("InspectorDiffScroll")!.IsEffectivelyVisible,
                        "the recorded file starts expanded with its own two lines and exact workspace-relative title");
                }
                void Press(Button target, int settleMs = 150)
                {
                    target.BringIntoView();
                    Point? hit = null;
                    Wait(() =>
                    {
                        if (!window.IsActive || !target.IsEffectivelyVisible || !target.IsEffectivelyEnabled ||
                            target.Bounds.Width <= 0 || target.Bounds.Height <= 0 ||
                            target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window) is not { } at ||
                            window.InputHitTest(at) is not Visual visual ||
                            !(ReferenceEquals(target, visual) || target.IsVisualAncestorOf(visual))) return false;
                        hit = at; return true;
                    }, "exact physical pointer hit owns the current recorded-edit control");
                    var point = hit ?? throw new InvalidOperationException("Missing physical recorded edit hit.");
                    window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                    Pump(settleMs);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
            bool Durable() => observer.ListThreads().Count == threadIds.Length &&
                threadIds.Select(id => Exact(observer.GetThread(id))).SequenceEqual(sourceRecords) &&
                threadIds.Select(observer.ReadComposerDraftWriteGuard).SequenceEqual(sourceDrafts) &&
                observer.ReadComposerQueue().Count == 0 &&
                File.ReadAllBytes(full).SequenceEqual(targetBytes) && File.ReadAllBytes(other).SequenceEqual(otherBytes) &&
                File.GetLastWriteTimeUtc(full) == targetTime && File.GetLastWriteTimeUtc(other) == otherTime;
            static string Exact(ThreadRecord? record) => JsonSerializer.Serialize(record, LiberCodeJsonContext.Default.ThreadRecord);
        }
        finally { temp.Delete(recursive: true); }

        static ProviderStreamEvent Event(string status)
        {
            using var body = JsonDocument.Parse($$"""
                {"threadId":"local","turnId":"one","item":{"id":"edit","type":"fileChange","status":"{{status}}",
                 "changes":[{"path":"src/a.ts","kind":{"type":"update","move_path":null},"diff":"@@ -1 +1 @@\n-before\n+after\n"}] } }
                """);
            return (ProviderStreamEvent)typeof(CodexCliDriver).GetMethod("ProjectNotification", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, ["item/completed", body.RootElement, new HashSet<string>()])!;
        }

        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = repo.FullName, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.Environment.Remove(key);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_NO_LAZY_FETCH"] = "1";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Require(process.ExitCode == 0, "disposable local Git: " + error);
            return output.TrimEnd('\r', '\n');
        }

        static void Wait(Func<bool> ready, string message)
        {
            for (var i = 0; i < 200 && !ready(); i++) Pump(25);
            Require(ready(), message);
        }
    }
}
