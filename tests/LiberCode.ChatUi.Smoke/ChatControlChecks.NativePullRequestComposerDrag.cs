using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ThreadPullRequestsPanel's typed PR drag, a native local subset.
    // Real pointer source and mounted main composer, synthetic previously
    // authenticated snapshot; no repository query, provider, or OS drag.
    internal static void NativePullRequestComposerDrag()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "fixture-pr-drag";
        const string route = "github.com/owner/fixture";
        const string url = "https://github.com/owner/fixture/pull/73";
        const string markdown = "[#73](https://github.com/owner/fixture/pull/73)";
        const string draft = "Keep exact authored draft";
        const string otherDraft = "Keep other draft";
        var root = Directory.CreateTempSubdirectory("native-pr-composer-drag-");
        var priorPath = Environment.GetEnvironmentVariable("PATH");
        TaskCompletionSource<DragDropEffects>? transport = null;
        try
        {
            Environment.SetEnvironmentVariable("PATH", root.CreateSubdirectory("empty").FullName);
            var checkout = root.CreateSubdirectory("checkout").FullName;
            var db = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, checkout);
            var first = store.CreateThread(project, "Fixture", "First local", Selection);
            var second = store.CreateThread(project, "Fixture", "Other local", Selection);
            store.WriteComposerDraft(first.ThreadId, draft);
            store.WriteComposerDraft(second.ThreadId, otherDraft);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var vm = new MainWindowViewModel(store) { ActiveThread = first, IsSidebarOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            // Only an inert local PR list responder is injected. Production
            // snapshot parsing, binding and list construction still run.
            const string json = """
                [{"number":73,"title":"Verified local snapshot","state":"OPEN","url":"https://github.com/owner/fixture/pull/73",
                  "headRefName":"feature","baseRefName":"main","updatedAt":"2026-01-01T00:00:00Z"}]
                """;
            var reads = 0;
            var machine = new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                Require(directory == checkout, "only the isolated checkout is admitted by the inert fixture");
                if (exe == "git" && args[0] == "remote")
                    return Task.FromResult((0, "origin https://github.com/owner/fixture.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]),
                    "only a synthetic local PR list response is permitted");
                Interlocked.Increment(ref reads);
                return Task.FromResult((0, json, ""));
            });
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, new GitHubSourceControlService(machine));
            var window = new MainWindow { Width = 1440, Height = 920, DataContext = vm };
            // Mounted foreign surface deliberately shares the same VM and
            // draft; only the actual source MainWindow has drag authority.
            var foreignComposer = new Composer { DataContext = vm };
            var foreign = new Window { Width = 800, Height = 500, Content = foreignComposer };
            foreign.Show();
            window.Show(); window.Activate();
            try
            {
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<Border>("InputCard")!;
                var foreignInput = foreignComposer.FindControl<Border>("InputCard")!;
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                var grantFormat = DataFormat.CreateStringApplicationFormat("libercode-composer-pull-request-grant");
                var transportProperty = typeof(RightPanelTabs).GetProperty("PullRequestComposerDragTransport", hidden);
                IDataTransfer? sent = null;
                var starts = 0;
                Point last = default;
                Func<PointerPressedEventArgs, IDataTransfer, DragDropEffects, Task<DragDropEffects>> intercept = (_, data, effects) =>
                {
                    Require(effects == DragDropEffects.Move, "only the exact native move-intent drag is offered");
                    starts++;
                    sent = data;
                    transport = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return transport.Task;
                };
                transportProperty?.SetValue(inspector, intercept);
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => window.IsActive && vm.ActiveThread?.ThreadId == first.ThreadId &&
                    editor.Text == draft && input.IsEffectivelyVisible && inspector.IsEffectivelyVisible &&
                    vm.IsPullRequestTab && vm.InspectorRecentPullRequests.Count == 1 &&
                    Volatile.Read(ref reads) > 0,
                    "actual source MainWindow, editable composer and inert production PR response mounted");
                var row = vm.InspectorRecentPullRequests.Single();
                var parsed = row.Model;
                Require(parsed.Number == 73 && parsed.Url == url &&
                    typeof(PullRequestItemViewModel).GetProperty("ReviewDraftSource", hidden)!.GetValue(row) is not null &&
                    typeof(MainWindowViewModel).GetMethod("CurrentComposerPullRequests", hidden)!.Invoke(vm, null) is not null,
                    "production responder bound exact snapshot and authenticated row owner");
                vm.BackToPullRequestListCommand.Execute(null);
                WaitFor(() => Row(row) is not null && vm.IsPullRequestListVisible && vm.IsPullRequestTab,
                    "actual locally admitted exact PR list button mounted");
                var readBaseline = Volatile.Read(ref reads);
                Require(Exact(draft) && vm.Providers.Count == 0 && vm.SelectedPullRequest is null &&
                    vm.InspectorRecentPullRequests.Count == 1 && vm.ActiveThread?.ThreadId == first.ThreadId,
                    "preflight exact loaded PR, ordinary owner, no provider, no existing selection");
                Console.WriteLine("Native PR composer drag preflight: exact mounted local PR row and ordinary durable draft.");
                Begin(Row(row)!);
                if (transportProperty is null && sent is null && starts == 0 && Exact(draft))
                    Console.WriteLine("Native PR composer drag red: real loaded PR row produces no private composer drag on physical pointer movement.");
                WaitFor(() => sent is not null && transport is not null,
                    "native PR row should start a private composer drag from real physical movement");
                var canceled = sent!;
                Require(canceled.Formats.SequenceEqual([grantFormat]) &&
                    canceled.TryGetValue(grantFormat) is { Length: 32 } && vm.SelectedPullRequest is null,
                    "the actual source offers only one opaque grant, no PR text/url/file and no click-through selection");
                Finish(DragDropEffects.None);
                Require(Dispatch(input, DragDrop.DropEvent, canceled).DragEffects == DragDropEffects.None && Exact(draft),
                    "canceled exact grant cannot replay");
                Pump(750);
                var modifiedAt = Center(Row(row)!, window);
                window.MouseMove(modifiedAt);
                window.MouseDown(modifiedAt, MouseButton.Left, RawInputModifiers.Control);
                window.MouseMove(new Point(20, modifiedAt.Y),
                    RawInputModifiers.Control | RawInputModifiers.LeftMouseButton);
                Pump(130);
                window.MouseUp(new Point(20, modifiedAt.Y), MouseButton.Left);
                Pump(100);
                Require(starts == 1 && Exact(draft) && vm.SelectedPullRequest is null,
                    "modified physical pointer gesture does not start a default PR drag");
                Console.WriteLine("Native PR composer drag vector: real source pointer, opaque grant, cancellation/replay and modified gesture refused.");

                Begin(Row(row)!);
                WaitFor(() => sent is not null, "fresh exact mounted source starts a distinct grant");
                var current = sent!;
                Require(current.TryGetValue(grantFormat) != canceled.TryGetValue(grantFormat), "fresh grant is distinct");
                var foreignDrop = Dispatch(foreignInput, DragDrop.DropEvent, current);
                Require(foreignDrop.Handled && foreignDrop.DragEffects == DragDropEffects.None && Exact(draft),
                    "foreign mounted window sharing the same VM cannot receive or consume grant");
                var forged = new DataTransfer();
                forged.Add(DataTransferItem.Create(grantFormat, "forged-foreign-token"));
                Require(Dispatch(input, DragDrop.DropEvent, forged).DragEffects == DragDropEffects.None && Exact(draft),
                    "forged token cannot address the local draft");
                var unreadable = new DataTransfer();
                unreadable.Add(DataTransferItem.Create(grantFormat, () => throw new IOException("fixture unreadable grant")));
                Require(Dispatch(input, DragDrop.DropEvent, unreadable).DragEffects == DragDropEffects.None && Exact(draft),
                    "unreadable opaque grant fails closed without touching draft or consuming active grant");
                var duplicateItems = new DataTransfer();
                duplicateItems.Add(DataTransferItem.Create(grantFormat, current.TryGetValue(grantFormat)!));
                duplicateItems.Add(DataTransferItem.Create(grantFormat, current.TryGetValue(grantFormat)!));
                Require(Dispatch(input, DragDrop.DropEvent, duplicateItems).DragEffects == DragDropEffects.None && Exact(draft),
                    "two same-format items do not identify one opaque grant");
                var mixed = new DataTransfer();
                mixed.Add(DataTransferItem.Create(grantFormat, current.TryGetValue(grantFormat)!));
                mixed.Add(DataTransferItem.Create(DataFormat.Text, "untrusted fallback text"));
                Require(Dispatch(input, DragDrop.DropEvent, mixed).DragEffects == DragDropEffects.None && Exact(draft),
                    "mixed payload cannot inject text or consume an active grant");
                var over = Dispatch(input, DragDrop.DragOverEvent, current);
                Require(over.Handled && over.DragEffects == DragDropEffects.Move &&
                    input.Classes.Contains("attachmentDrop") && Exact(draft),
                    "actual same-window preview admits exact private grant without writing");
                var drop = Dispatch(input, DragDrop.DropEvent, current);
                var appended = draft + " " + markdown + " ";
                Require(drop.Handled && drop.DragEffects == DragDropEffects.Move &&
                    !input.Classes.Contains("attachmentDrop"), "exact local drop consumes once");
                WaitFor(() => editor.Text == appended && vm.ComposerText == appended,
                    "actual native edit appends canonical existing PR token only");
                Flush();
                Require(Exact(appended) && editor.CaretIndex == appended.Length && vm.Attachments.Count == 0 &&
                    vm.SelectedPullRequest is null && Dispatch(input, DragDrop.DropEvent, current).DragEffects == DragDropEffects.None,
                    "single accepted grant leaves exact caret, no PR selection, no attachments, no replay");
                Require(Volatile.Read(ref reads) == readBaseline,
                    "drag and draft append make no new PR list read even of the inert service");
                var linked = typeof(MainWindowViewModel).GetField("_composerDraftPullRequests", hidden)!.GetValue(vm);
                Require(linked?.GetType().GetProperty("Linked")?.GetValue(linked) is
                    IEnumerable<ComposerPullRequestMatches.Candidate> linkedItems &&
                    linkedItems.Single() is { Key.Number: 73, Markdown: markdown },
                    "actual accepted drag records the exact same trusted draft reference model as explicit PR autocomplete");
                Finish(DragDropEffects.Move);
                Require(Dispatch(input, DragDrop.DropEvent, current).DragEffects == DragDropEffects.None && Exact(appended),
                    "completed grant is retired after transport");
                Console.WriteLine("Native PR composer drag vector: foreign/mixed/multi-item/forged/unreadable denied, one real same-window append, exact durable draft and caret.");

                Begin(Row(row)!);
                WaitFor(() => sent is not null, "new active grant before replacing loaded snapshot");
                var stale = sent!;
                // Same value, but a new admitted snapshot and source row are
                // distinct identities. No data is fetched during replacement.
                var replacement = new PullRequestItemViewModel(parsed);
                Remember(replacement);
                WaitFor(() => Row(replacement) is not null, "real replacement row mounted");
                Require(Dispatch(input, DragDrop.DropEvent, stale).DragEffects == DragDropEffects.None && Exact(appended),
                    "stale old loaded row cannot append into same draft");
                Finish(DragDropEffects.None);
                Console.WriteLine("Native PR composer drag vector: exact same-value snapshot/row replacement revokes stale grant.");

                Begin(Row(replacement)!);
                WaitFor(() => sent is not null, "fresh exact grant before switching current conversation");
                var oldVisit = sent!;
                vm.ActiveThread = second;
                WaitFor(() => editor.Text == otherDraft && vm.ActiveThread?.ThreadId == second.ThreadId,
                    "actual second draft loaded");
                Require(Dispatch(input, DragDrop.DropEvent, oldVisit).DragEffects == DragDropEffects.None &&
                    observer.ReadComposerDraft(first.ThreadId) == appended &&
                    vm.ComposerText == otherDraft && observer.ReadComposerDraft(second.ThreadId) == otherDraft,
                    "old source grant cannot cross a conversation visit even in the same project");
                Finish(DragDropEffects.None);
                Require(observer.ReadComposerQueue().Count == 0 && observer.ListThreads().All(thread => thread.Turns.Count == 0) &&
                    vm.Attachments.Count == 0, "no provider dispatch, queue, or attachment side effect");
                Console.WriteLine("Native PR composer drag accepted: one-use loaded canonical local PR token, foreign window and stale visit refused, no dispatch.");

                void Remember(PullRequestItemViewModel item)
                {
                    typeof(MainWindowViewModel).GetMethod("RememberComposerPullRequests", hidden)!
                        .Invoke(vm, [checkout, route, new[] { parsed }]);
                    typeof(MainWindowViewModel).GetMethod("BindInspectorReviewDraftSource", hidden)!
                        .Invoke(vm, [item, route, checkout]);
                    vm.InspectorRecentPullRequests.Clear();
                    vm.InspectorRecentPullRequests.Add(item);
                    Pump(100);
                }
                void Flush() => typeof(MainWindowViewModel).GetMethod("FlushComposerTextDraft", hidden)!.Invoke(vm, null);
                bool Exact(string expected) => vm.ActiveThread?.ThreadId == first.ThreadId &&
                    editor.Text == expected && vm.ComposerText == expected && observer.ReadComposerDraft(first.ThreadId) == expected &&
                    observer.ReadComposerDraft(second.ThreadId) == otherDraft && observer.ReadComposerQueue().Count == 0 &&
                    observer.ListThreads().All(thread => thread.Turns.Count == 0);
                Button? Row(PullRequestItemViewModel item) => inspector.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(button => button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, item) &&
                        button.Classes.Contains("row"));
                void Begin(Button source)
                {
                    sent = null; transport = null;
                    Pump(750);
                    var center = Center(source, window);
                    Require(window.InputHitTest(center) is Visual hit &&
                        (ReferenceEquals(hit, source) || source.IsVisualAncestorOf(hit)),
                        "actual physical pointer targets the exact PR list row");
                    window.MouseMove(center); window.MouseDown(center, MouseButton.Left);
                    last = new Point(center.X - 19, center.Y);
                    window.MouseMove(last, RawInputModifiers.LeftMouseButton);
                    Pump(150);
                }
                void Finish(DragDropEffects effect)
                {
                    window.MouseUp(last, MouseButton.Left);
                    Require(transport is not null && transport.TrySetResult(effect), "real source drag transport finishes");
                    Pump(130);
                }
            }
            finally
            {
                transport?.TrySetResult(DragDropEffects.None);
                window.Close(); foreign.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", priorPath);
            root.Delete(recursive: true);
        }

        static DragEventArgs Dispatch(Border target, RoutedEvent<DragEventArgs> routed, IDataTransfer data)
        {
            var factory = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(item => item.GetParameters().Any(parameter => parameter.ParameterType == typeof(IDataTransfer)));
            var parameters = factory.GetParameters().Select<ParameterInfo, object>(parameter => parameter.ParameterType switch
            {
                var type when type.IsInstanceOfType(routed) => routed,
                var type when type.IsInstanceOfType(data) => data,
                var type when type == typeof(Point) => new Point(100, 50),
                var type when type == typeof(KeyModifiers) => KeyModifiers.None,
                var type when type == typeof(DragDropEffects) => DragDropEffects.Move,
                var type when type.IsInstanceOfType(target) => target,
                _ => throw new InvalidOperationException("Unexpected installed Avalonia drag event signature.")
            }).ToArray();
            var delivery = (DragEventArgs)factory.Invoke(parameters);
            delivery.DragEffects = DragDropEffects.Move;
            target.RaiseEvent(delivery);
            return delivery;
        }
    }
}
