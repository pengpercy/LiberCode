using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeUnsupportedFollowUpQueue()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-unsupported-followup-queue";
        const string preference = "client.composer.followUp";
        const string confirmedDraft = "  Keep these literal draft lines.\n  Second line.";
        const string keyboardDraft = "A distinct literal keyboard queue draft.";
        const string heldEnterDraft = "A new draft typed before Enter is released.";
        const string uncertainDraft = "Do not silently queue this unconfirmed Codex draft.";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.FullName;
        var path = Path.Combine(root, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(path);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSetting("project.location:" + project, root);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var unsupported = new ModelSelection("offline-opencode-queue", ProviderDriverKind.OpenCode, "offline-queue", "");
        var ambiguous = new ModelSelection("offline-codex-queue", ProviderDriverKind.Codex, "offline-guide", "");
        var confirmed = store.CreateThread(project, "Fixture", "Accepted unsupported follow-up", unsupported);
        var unconfirmed = store.CreateThread(project, "Fixture", "Unconfirmed Codex follow-up", ambiguous);
        store.WriteComposerDraft(confirmed.ThreadId, confirmedDraft);
        store.WriteComposerDraft(unconfirmed.ThreadId, uncertainDraft);
        var initialPreference = new ComposerPreferences(FollowUp: ComposerFollowUp.Steer);
        store.WriteSettings(initialPreference.StorageEntries());
        var persistedSteer = reader.ReadSetting(preference);
        var accepted = AcceptedReceipt(confirmed.ThreadId);
        var pending = StartingReceipt(unconfirmed.ThreadId);
        var workspace = new MainWindowViewModel(store) { IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        var ownerType = typeof(MainWindowViewModel);
        var router = (ProviderRouter)ownerType.GetField("_providerRouter", hidden)!.GetValue(workspace)!;
        var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
            .GetField("_drivers", hidden)!.GetValue(router)!;
        var rejectedOpenCode = new NoFollowUpLaunchDriver(unsupported.Driver);
        var rejectedCodex = new NoFollowUpLaunchDriver(ambiguous.Driver);
        drivers[unsupported.Driver] = rejectedOpenCode;
        drivers[ambiguous.Driver] = rejectedCodex;
        ownerType.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace,
            new ProviderInstanceInfo[] { FixtureProvider(unsupported), FixtureProvider(ambiguous) });
        var executions = (IDictionary)ownerType.GetField("_activeProviderExecutions", hidden)!.GetValue(workspace)!;
        var runs = (IDictionary)ownerType.GetField("_liveRuns", hidden)!.GetValue(workspace)!;
        var scopeType = ownerType.GetNestedType("ProviderExecutionScope", BindingFlags.NonPublic)!;
        using var acceptedRun = new CancellationTokenSource();
        using var ambiguousRun = new CancellationTokenSource();
        SeedRun(confirmed, unsupported, acceptedRun, replyObserved: true);
        SeedRun(unconfirmed, ambiguous, ambiguousRun, replyObserved: false);
        workspace.ActiveThread = confirmed with { Status = ThreadStatus.Running };

        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 950, Height = 560, Content = composer };
        try
        {
            window.Show(); window.Activate();
            var ordinarySend = composer.FindControl<Button>("FollowUpSendButton")!;
            var explicitQueue = composer.FindControl<Button>("QueueOnlyFollowUpSendButton");
            var send = explicitQueue ?? ordinarySend;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            WaitFor(() => window.IsActive && send.IsEffectivelyVisible && send.IsEffectivelyEnabled &&
                send.Bounds.Width > 0 && workspace.IsActiveThreadRunning && workspace.CanSendActiveFollowUp &&
                !workspace.CanSteer && workspace.SelectedProvider?.Driver == ProviderDriverKind.OpenCode &&
                editor.Text == confirmedDraft && workspace.ComposerText == confirmedDraft && NoProviderCalls(),
                "the exact accepted local unsupported provider run and saved composer draft are physically mounted");
            Require(reader.ReadProviderStartup(confirmed.ThreadId) == accepted &&
                reader.ReadProviderStartup(unconfirmed.ThreadId) == pending &&
                reader.ReadComposerQueue().Count == 0 &&
                ComposerPreferences.Read(reader.ReadSetting).FollowUp == ComposerFollowUp.Steer &&
                reader.GetThread(confirmed.ThreadId)!.Turns.Count == 0 && OwnsHit(send),
                "the native primary button belongs to the synthetic accepted run, not a pending or external provider");
            Console.WriteLine("Native unsupported follow-up preflight: accepted local non-steer run with a real enabled composer and saved Steer preference.");
            Require(ReferenceEquals(send, explicitQueue) && QueueNamed(send),
                "W1203 red: a confirmed non-steer busy owner must expose an explicit Queue primary action");

            var pointer = Center(send, window);
            window.MouseMove(pointer);
            window.MouseDown(pointer, MouseButton.Right);
            window.MouseUp(pointer, MouseButton.Right);
            Pump(200);
            Require(send.ContextMenu?.IsOpen != true &&
                !window.OpenedPopups.Any(p => p.Child is ContextMenu { IsOpen: true }),
                "the real unsupported Queue primary has no alternate follow-up context menu");
            Require(OwnsHit(send) && editor.Text == confirmedDraft && reader.ReadComposerQueue().Count == 0,
                "opening the absent alternate did not consume or edit anything");
            Click(window, send);
            WaitFor(() => editor.Text.Length == 0 && workspace.ComposerText.Length == 0 &&
                workspace.QueuedPrompts.Count == 1 && reader.ReadComposerQueue().SingleOrDefault() is { } item &&
                item.ThreadId == confirmed.ThreadId && item.Text == confirmedDraft && !item.Claimed,
                "one actual Queue click persists exactly the owned literal text and clears only the clicked draft");
            var queued = reader.ReadComposerQueue().Single();
            Require(queued.Id != Guid.Empty && queued.Selection.InstanceId == unsupported.InstanceId &&
                queued.Selection.Driver == unsupported.Driver && queued.Selection.ModelId == unsupported.ModelId &&
                queued.ReplyTurnId is null && queued.Attachments is null or { Length: 0 } &&
                reader.ReadComposerDraft(confirmed.ThreadId) is null or "" &&
                reader.ReadComposerDraft(unconfirmed.ThreadId) == uncertainDraft &&
                reader.ReadProviderStartup(confirmed.ThreadId) == accepted && NoProviderCalls(),
                "the actual queue uses the captured owner and model, no real send, steer, attachment, peer mutation or provider startup");

            workspace.ComposerText = keyboardDraft;
            WaitFor(() => editor.Text == keyboardDraft && send.IsEffectivelyVisible && send.IsEffectivelyEnabled,
                "the same confirmed owner exposes an enabled Queue primary for the distinct keyboard draft");
            Require(editor.Focus() && editor.IsFocused && !workspace.IsComposerMenuOpen,
                "real editor focus owns the primary keyboard path");
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            Pump(200);
            Require(editor.Text == keyboardDraft && workspace.ComposerText == keyboardDraft &&
                reader.ReadComposerQueue().SingleOrDefault() is { } stillQueued && SameQueueItem(queued, stillQueued) &&
                NoProviderCalls(), "physical Ctrl+Enter does not expose or invoke an unavailable alternate");

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            WaitFor(() => workspace.ComposerText.Length == 0 && editor.Text.Length == 0 &&
                reader.ReadComposerQueue().Count == 2, "one physical primary Enter queues one distinct follow-up");
            var keyboardQueued = reader.ReadComposerQueue().Single(item => item.Id != queued.Id);
            Require(keyboardQueued.ThreadId == queued.ThreadId && keyboardQueued.Selection == queued.Selection &&
                keyboardQueued.Text == keyboardDraft && !keyboardQueued.Claimed &&
                keyboardQueued.QueueOrder > queued.QueueOrder && QueueUnchanged(queued, keyboardQueued) && NoProviderCalls(),
                "physical Enter uses the same exact queue owner and appends once without dispatch");

            Require(editor.IsFocused, "the first Enter leaves the same real editor focused with no intervening keyup");
            window.KeyTextInput(heldEnterDraft);
            WaitFor(() => editor.IsFocused && editor.Text == heldEnterDraft && workspace.ComposerText == heldEnterDraft &&
                send.IsEffectivelyVisible && send.IsEffectivelyEnabled,
                "the same editor accepts a new draft while Enter is still physically down");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(250);
            Require(editor.IsFocused && editor.Text == heldEnterDraft && workspace.ComposerText == heldEnterDraft &&
                QueueUnchanged(queued, keyboardQueued) && NoProviderCalls(),
                "native composer repeat Enter red: the held key cannot enqueue or consume the new focused draft");
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(60);
            Require(editor.IsFocused && editor.Text == heldEnterDraft && QueueUnchanged(queued, keyboardQueued),
                "releasing the held Enter does not consume the draft");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            WaitFor(() => workspace.ComposerText.Length == 0 && editor.Text.Length == 0 &&
                reader.ReadComposerQueue().Count == 3, "a fresh physical Enter after release queues the new draft");
            var freshQueued = reader.ReadComposerQueue().Single(item => item.Id != queued.Id && item.Id != keyboardQueued.Id);
            Require(freshQueued.ThreadId == queued.ThreadId && freshQueued.Selection == queued.Selection &&
                freshQueued.Text == heldEnterDraft && !freshQueued.Claimed && freshQueued.QueueOrder > keyboardQueued.QueueOrder &&
                QueueUnchanged(queued, keyboardQueued, freshQueued) && NoProviderCalls(),
                "only the fresh press appends the second keyboard draft without dispatch or changing the first receipts");

            workspace.ActiveThread = unconfirmed with { Status = ThreadStatus.Running };
            WaitFor(() => editor.Text == uncertainDraft && workspace.SelectedProvider?.Driver == ProviderDriverKind.Codex &&
                workspace.IsActiveThreadRunning && !workspace.CanSteer && ordinarySend.IsEffectivelyVisible &&
                ordinarySend.IsEffectivelyEnabled && OwnsHit(ordinarySend), "the reused native composer now belongs to a distinct ambiguous busy Codex");
            Require(explicitQueue?.IsEffectivelyVisible != true && !QueueNamed(ordinarySend) && reader.ReadProviderStartup(unconfirmed.ThreadId) == pending &&
                ComposerPreferences.Read(reader.ReadSetting).FollowUp == ComposerFollowUp.Steer,
                "a temporarily unconfirmed steer-capable owner is not incorrectly announced as the unsupported Queue route");
            Click(window, ordinarySend);
            Pump(200);
            Require(workspace.ComposerText == uncertainDraft && editor.Text == uncertainDraft &&
                reader.ReadComposerDraft(unconfirmed.ThreadId) == uncertainDraft &&
                QueueUnchanged(queued, keyboardQueued, freshQueued) && NoProviderCalls(),
                "the unconfirmed owner preserves its draft and the prior exact queue entry without sending or steering");
            Require(reader.ReadSetting(preference) == persistedSteer &&
                reader.GetThread(confirmed.ThreadId)!.Turns.Count == 0 && reader.GetThread(unconfirmed.ThreadId)!.Turns.Count == 0 &&
                workspace.ActiveThread?.ThreadId == unconfirmed.ThreadId,
                "Queue presentation never changes the global preference, either transcript or an unrelated active-owner visit");
            Console.WriteLine("Native unsupported follow-up accepted: exact visible Queue, no alternate, one local enqueue per mouse/keyboard activation, ambiguous draft untouched.");

            bool OwnsHit(Button button) => window.InputHitTest(Center(button, window)) is Visual hit &&
                (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit));
        }
        finally
        {
            window.Close();
            runs.Clear();
            executions.Clear();
            ownerType.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
        }

        ProviderStartupReceipt StartingReceipt(string id) =>
            store.TryReserveProviderStartup(id, Guid.NewGuid().ToString("N"), new string('a', 64))
            ?? throw new InvalidOperationException("Unable to seed an inert startup owner.");
        ProviderStartupReceipt AcceptedReceipt(string id)
        {
            var reserved = StartingReceipt(id);
            var entering = store.TryMarkProviderStartupWrite(reserved)
                ?? throw new InvalidOperationException("Unable to stage the synthetic fixture's accepted startup.");
            return store.TryAcknowledgeProviderStartup(entering)
                ?? throw new InvalidOperationException("Unable to seal the synthetic fixture's accepted startup.");
        }

        void SeedRun(ThreadRecord thread, ModelSelection selection, CancellationTokenSource run, bool replyObserved)
        {
            runs.Add(thread.ThreadId, run);
            var scope = Activator.CreateInstance(scopeType, selection, thread.RuntimeMode, thread.InteractionMode,
                true, true, null)!;
            if (replyObserved)
            {
                // The old binary has no evidence member; leave it absent so it reaches the same semantic gate.
                var observed = scopeType.GetProperty("OpenCodeReplyObserved",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                observed?.SetValue(scope, true);
                Require(observed is null || observed.GetValue(scope) is true,
                    "the new fixture owns exact in-memory OpenCode output evidence, never a launched process");
            }
            executions.Add(thread.ThreadId, scope);
        }

        ProviderInstanceInfo FixtureProvider(ModelSelection selection) => new(selection.InstanceId, selection.Driver,
            "No process fixture", "", true, true, [new(selection.ModelId, "Inert fixture", selection.Driver, [], "")],
            new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root));

        bool QueueUnchanged(params StoredComposerPrompt[] expected) =>
            reader.ReadComposerQueue() is { } items && items.Count == expected.Length &&
            expected.All(before => SameQueueItem(before, items.SingleOrDefault(item => item.Id == before.Id)));
        static bool SameQueueItem(StoredComposerPrompt before, StoredComposerPrompt? after) => after is not null &&
            after.Id == before.Id && after.ThreadId == before.ThreadId && after.Text == before.Text &&
            after.Selection == before.Selection && after.QueueOrder == before.QueueOrder && !after.Claimed &&
            after.ReplyTurnId == before.ReplyTurnId && after.Attachments is null or { Length: 0 };
        bool NoProviderCalls() => rejectedOpenCode.Calls == 0 && rejectedCodex.Calls == 0;
        static bool QueueNamed(Button button) => AutomationProperties.GetName(button) is "Queue" or "排队";
    }

    private sealed class NoFollowUpLaunchDriver(ProviderDriverKind kind) : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => kind;
        public string DisplayName => "Follow-up no-launch probe";
        public int Calls { get; private set; }
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("This fixture must never probe or launch a provider.");
        }

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls++;
            await Task.Yield();
            yield return new(ProviderStreamEventKind.Error, "This fixture must never dispatch a turn.");
        }
    }
}
