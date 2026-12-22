using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesOwnedEditRefresh()
    {
        // Frozen projectFilesQueryState.refresh.test.tsx:144.
        // Only an authenticated local native file-change mutates the listing revision.
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false"))
            throw new InvalidOperationException("This fixture requires the Linux inert provider setup.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "owned-files-edit-refresh";
        var fixture = Directory.CreateTempSubdirectory("libercode-owned-tree-edit-");
        try
        {
            var checkout = fixture.CreateSubdirectory("checkout");
            var src = checkout.CreateSubdirectory("src");
            var unopened = checkout.CreateSubdirectory("unopened");
            File.WriteAllText(Path.Combine(src.FullName, "original.ts"), "export const retained = 1;\n");
            File.WriteAllText(Path.Combine(unopened.FullName, "hidden.ts"), "export {};\n");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.sqlite"));
            var selection = new ModelSelection(project, ProviderDriverKind.Codex, "fixture-model", "");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:" + project, checkout.FullName);
            var thread = store.CreateThread(project, "Fixture", "Owned file mutation", selection);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var type = typeof(MainWindowViewModel);
            var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            var driver = new OwnedFilesEditEvents(checkout.FullName);
            drivers[driver.Kind] = driver;
            type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new ProviderInstanceInfo[]
            {
                new(selection.InstanceId, driver.Kind, "Offline Codex", "", true, true,
                    [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: fixture.FullName))
            });
            vm.ActiveThread = null;
            vm.ActiveThread = thread;
            var window = new MainWindow { Width = 1360, Height = 900, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                vm.SelectInspectorTabCommand.Execute("Files");
                var panel = window.FindControl<RightPanelTabs>("Inspector")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                Click(window, Row("src"));
                WaitFor(() => Find("src/original.ts") is not null && Find("unopened") is not null,
                    "real initial local Files listing and independently closed folder are visible");
                var ownerField = type.GetField("_fileTreeReload", hidden)!;
                var owner = ownerField.GetValue(vm)!;
                var sequence = (LocalFileTreeReadSequence)owner.GetType().GetProperty("Sequence")!.GetValue(owner)!;
                var requested = typeof(LocalFileTreeReadSequence).GetField("_requested", hidden)!;
                long Requests() => (long)requested.GetValue(sequence)!;
                WaitFor(() => !sequence.IsPending, "the owned initial file scan has settled");
                var before = Requests();
                var initial = vm.VisibleFileTreeNodes.ToArray();
                var selected = (FileTreeNode)Row("src").CommandParameter!;
                var closed = (FileTreeNode)Row("unopened").CommandParameter!;
                var childrenLoaded = typeof(FileTreeNode).GetField("ChildrenLoaded", hidden)!;
                bool ClosedLoaded() => (bool)childrenLoaded.GetValue(closed)!;
                Require(selected.IsExpanded && selected.IsSelected && !closed.IsExpanded && !ClosedLoaded(),
                    "initial expansion and selection are real, with closed subtree not read");

                vm.ComposerText = "Create files in the local offline fixture.";
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                WaitFor(() => send.IsEffectivelyVisible && send.IsEffectivelyEnabled &&
                    window.InputHitTest(Center(send, window)) is Visual hit &&
                    (ReferenceEquals(hit, send) || send.IsVisualAncestorOf(hit)), "real Send owns pointer");
                Click(window, send);
                WaitFor(() => vm.IsActiveThreadRunning && driver.Starts == 1, "the direct local fake provider is running");
                var turn = vm.ActiveTurns.Single();
                driver.Advance();
                Marker("start-one");
                Require(ReferenceEquals(owner, ownerField.GetValue(vm)) && Requests() == before && !sequence.IsPending,
                    "a running file item does not invalidate the listing before success");
                File.WriteAllText(Path.Combine(src.FullName, "added.ts"), "export const added = 2;\n");
                Require(Find("src/added.ts") is null, "the actual new file is not yet visible before the authenticated completion");
                driver.Advance();
                Marker("done-one");
                Console.WriteLine("native Files owned edit preflight: real mounted tree, actual sibling file, current local Codex completed mutation");
                if (Requests() == before)
                    Console.WriteLine("native Files owned edit old outcome: completed local mutation left the listing revision unchanged");
                Require(Requests() == before + 1,
                    "native Files owned edit red: completed owned local edit must invalidate the existing Files listing exactly once");
                WaitFor(() => !sequence.IsPending && Find("src/added.ts") is not null,
                    "the real added file becomes visible without manual refresh");
                Require(ReferenceEquals(owner, ownerField.GetValue(vm)) &&
                    vm.VisibleFileTreeNodes.Where(node => node.RelativePath.Replace('\\', '/') != "src/added.ts")
                        .SequenceEqual(initial, ReferenceEqualityComparer.Instance) && selected.IsSelected && selected.IsExpanded &&
                    !ClosedLoaded() && Find("unopened/hidden.ts") is null,
                    "refresh reuses the original tree, selection, expansion and previously loaded scope");

                driver.Advance(); Marker("ignored-events");
                Pump(100);
                Require(Requests() == before + 1 && !sequence.IsPending,
                    "duplicate completion, foreign binding and unsuccessful file_change must not refresh");
                File.Delete(Path.Combine(src.FullName, "added.ts"));
                driver.Advance(); Marker("done-two");
                Require(Requests() == before + 2, "a distinct authenticated successful local mutation requests the next revision");
                WaitFor(() => !sequence.IsPending && Find("src/added.ts") is null,
                    "confirmed delete refresh removes the real row");
                Require(vm.VisibleFileTreeNodes.SequenceEqual(initial, ReferenceEqualityComparer.Instance) &&
                    selected.IsSelected && selected.IsExpanded && !ClosedLoaded() &&
                    File.ReadAllText(Path.Combine(src.FullName, "original.ts")) == "export const retained = 1;\n" &&
                    !File.Exists(Path.Combine(checkout.FullName, "foreign.ts")) && driver.Starts == 1,
                    "only the authorized existing listing changed; no provider path was executed or opened");
                ToggleInspector();
                WaitFor(() => !vm.IsRightPanelOpen && panel.IsEffectivelyVisible == false,
                    "ordinary physical inspector close hides the Files tree");
                File.WriteAllText(Path.Combine(src.FullName, "hidden-edit.ts"), "export const hidden = 3;\n");
                driver.Advance(); Marker("hidden-done");
                Require(ReferenceEquals(owner, ownerField.GetValue(vm)) && Requests() == before + 2 && !sequence.IsPending,
                    "successful owned completion while Files is hidden must not invalidate its listing");
                ToggleInspector();
                WaitFor(() => vm.IsRightPanelOpen && vm.IsFilesTab && Find("src/original.ts") is not null,
                    "the ordinary physical inspector open returns to its existing Files view");
                driver.Advance(); Marker("hidden-replayed");
                Pump(100);
                Require(ReferenceEquals(owner, ownerField.GetValue(vm)) && Requests() == before + 2 &&
                    !sequence.IsPending && Find("src/hidden-edit.ts") is null,
                    "a duplicate hidden completion cannot retroactively refresh the reopened tree");
                var refresh = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    button.IsEffectivelyEnabled && ReferenceEquals(button.Command, vm.RefreshFileTreeCommand));
                Click(window, refresh);
                WaitFor(() => Requests() == before + 3 && !sequence.IsPending && Find("src/hidden-edit.ts") is not null,
                    "the normal manual Files refresh still admits the hidden local change");
                driver.Advance();
                WaitFor(() => !vm.IsActiveThreadRunning && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                    "the ordinary offline run completes exactly once");

                void ToggleInspector()
                {
                    var toggle = window.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        ReferenceEquals(button.Command, vm.ToggleRightPanelCommand));
                    WaitFor(() => window.InputHitTest(Center(toggle, window)) is Visual hit &&
                        (ReferenceEquals(hit, toggle) || toggle.IsVisualAncestorOf(hit)), "real inspector toggle owns pointer");
                    Click(window, toggle);
                }
                void Marker(string text) => WaitFor(() => turn.StreamingText.Contains(text, StringComparison.Ordinal),
                    "driver event was observed before marker " + text);
                Button? Find(string path) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(row =>
                    row.IsEffectivelyVisible && row.Bounds.Height > 0 && row.Classes.Contains("file-tree-row") &&
                    row.CommandParameter is FileTreeNode node && node.RelativePath.Replace('\\', '/') == path);
                Button Row(string path)
                {
                    WaitFor(() => Find(path) is not null, "native Files mounted row " + path);
                    return Find(path)!;
                }
            }
            finally
            {
                driver.ReleaseAll();
                window.Close();
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }

    private sealed class OwnedFilesEditEvents(string checkout) : IStreamingProviderDriver
    {
        private readonly TaskCompletionSource[] _steps = Enumerable.Range(0, 7)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        private int _step, _starts;
        internal int Starts => Volatile.Read(ref _starts);
        internal void Advance() => _steps[_step++].TrySetResult();
        internal void ReleaseAll() { foreach (var step in _steps) step.TrySetResult(); }
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Inert owned local edit events";
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No provider probe in the fixture.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _starts);
            Require(request.WorkingDirectory == checkout && request.Launch?.Remote is null && !request.IsDelegated,
                "only the direct local fixture checkout is allowed");
            yield return new(ProviderStreamEventKind.SessionIdentity, "fixture-tree-session", NativeTurnId: "fixture-tree-turn");
            await _steps[0].Task.WaitAsync(cancellationToken);
            yield return Project("one", "src/added.ts", "add", "in_progress", complete: false);
            yield return new(ProviderStreamEventKind.TextDelta, "start-one ");
            await _steps[1].Task.WaitAsync(cancellationToken);
            yield return Project("one", "src/added.ts", "add", "completed");
            yield return new(ProviderStreamEventKind.TextDelta, "done-one ");
            await _steps[2].Task.WaitAsync(cancellationToken);
            yield return Project("one", "src/added.ts", "add", "completed");
            yield return Project("foreign", "foreign.ts", "add", "completed", foreign: true);
            yield return Project("declined", "rejected.ts", "add", "declined");
            yield return new(ProviderStreamEventKind.TextDelta, "ignored-events ");
            await _steps[3].Task.WaitAsync(cancellationToken);
            yield return Project("two", "src/added.ts", "delete", "completed");
            yield return new(ProviderStreamEventKind.TextDelta, "done-two ");
            await _steps[4].Task.WaitAsync(cancellationToken);
            yield return Project("hidden", "src/hidden-edit.ts", "add", "completed");
            yield return new(ProviderStreamEventKind.TextDelta, "hidden-done ");
            await _steps[5].Task.WaitAsync(cancellationToken);
            yield return Project("hidden", "src/hidden-edit.ts", "add", "completed");
            yield return new(ProviderStreamEventKind.TextDelta, "hidden-replayed ");
            await _steps[6].Task.WaitAsync(cancellationToken);
            yield return new(ProviderStreamEventKind.Completed, "Done");

            static ProviderStreamEvent Project(string id, string path, string op, string status,
                bool complete = true, bool foreign = false)
            {
                var sourceThread = foreign ? "foreign-session" : "fixture-tree-session";
                const string sourceTurn = "fixture-tree-turn";
                using var json = JsonDocument.Parse($$"""
                    {"threadId":"{{sourceThread}}","turnId":"{{sourceTurn}}","item":{
                      "id":"{{id}}","type":"fileChange","status":"{{status}}",
                      "changes":[{"path":"{{path}}","kind":{"type":"{{op}}"},"diff":"export const added = 2;"}]} }
                    """);
                var type = typeof(CodexCliDriver);
                var project = type.GetMethod("ProjectNotification", BindingFlags.Static | BindingFlags.NonPublic)!;
                var bind = type.GetMethod("BindOwnedRecordedEdit", BindingFlags.Static | BindingFlags.NonPublic)!;
                var item = (ProviderStreamEvent)project.Invoke(null, [complete ? "item/completed" : "item/started",
                    json.RootElement, new HashSet<string>(StringComparer.Ordinal)])!;
                item = (ProviderStreamEvent)bind.Invoke(null, [item, sourceThread, sourceTurn,
                    "fixture-tree-session", sourceTurn, true])!;
                Require(item.IsOwnedCodexRecordedEdit == !foreign &&
                    (item.NativeFileChange is not null) == (complete && status == "completed"),
                    "the real adapter distinguishes exact ownership and successful native recorded edit");
                return item;
            }
        }
    }
}
