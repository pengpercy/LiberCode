using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAcpCompactTarget()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-native-acp-compact-fixture-");
        MainWindowViewModel? vm = null;
        Window? window = null;
        var transport = new CompactAcpComposerFixture();
        try
        {
            var file = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(file);
            var selection = new ModelSelection("fixture-acpv2", ProviderDriverKind.AcpRegistry, "default", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline ACP", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", AcpV2Preview: true));
            store.WriteSetting("project.location:acp-fixture", root.FullName);
            var thread = store.CreateThread("acp-fixture", "Fixture", "Exact ACP target", selection, RuntimeMode.FullAccess);
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter).GetField("_drivers", hidden)!
                .GetValue(router)!)[selection.Driver] = transport;
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == thread.ThreadId);
            var composer = new Composer { DataContext = vm };
            window = new Window { Width = 1050, Height = 700, Content = composer };
            window.Show();
            Pump(140);
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            Send("Initial explicit message");
            Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                "the native Composer establishes an actual exact previous ACP run");
            var baseline = store.GetThread(thread.ThreadId)!.Turns.Single();
            Require(baseline.Execution is { NativeSessionConfirmed: true, SessionId: CompactAcpComposerFixture.ExactSession } &&
                transport.Attempts.Count == 1, "an acknowledged original session is durably bound before compaction");

            Send("/compact");
            Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling,
                "the explicit ACP compaction request returned from its target capability check");
            Require(transport.Attempts.Count == 2 && transport.Attempts[1].Prompt.Trim() == "/compact" &&
                transport.Attempts[1].ConversationOwnerId == thread.ThreadId &&
                transport.Attempts[1].ResumeSessionId == CompactAcpComposerFixture.ExactSession,
                "the real Composer reached the already admitted ACP target for the command");
            Require(IsPinnedCompact(transport.Attempts[1]),
                "the real Composer submits /compact only through the exact pinned ACP compaction gate");
            Require(transport.Writes == 0 && vm.ComposerText == "/compact" &&
                store.GetThread(thread.ThreadId)!.Turns.Single().TurnId == baseline.TurnId,
                "the refused command is preserved and no false failed user turn is saved");

            const string originalRaw = " /compact  ";
            transport.RefusalBarrier = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Send(originalRaw);
            Await(() => transport.Attempts.Count == 3 && vm.IsActiveThreadRunning,
                "the exact command is queued in the inert native capability check while the draft remains owned");
            using (var other = SqliteOrchestrationEngine.OpenCurrentSchema(file))
            {
                Require(other.ReadComposerDraft(thread.ThreadId) == originalRaw,
                    "the full authored text remains durable before the provider confirms capability");
                other.WriteComposerDraft(thread.ThreadId, "new draft from another window");
                transport.RefusalBarrier.TrySetResult();
                Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling,
                    "the late refusal returns without touching durable composer input");
                Require(other.ReadComposerDraft(thread.ThreadId) == "new draft from another window" &&
                    other.GetThread(thread.ThreadId)!.Turns.Single().TurnId == baseline.TurnId &&
                    other.ReadComposerQueue().Count == 0,
                    "the refused command cannot overwrite newer cross-window text or add a history/queue item");
            }

            transport.Allow = true;
            // This separate explicit edit is a new user intent, not a restored draft.
            Send("/compact");
            Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling && store.GetThread(thread.ThreadId)!.Turns.Count == 2,
                "one explicit retry commits in the same native session when the fixture confirms support");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(file);
            var result = reopened.GetThread(thread.ThreadId)!.Turns;
            Require(transport.Attempts.Count == 4 && transport.Writes == 1 && IsPinnedCompact(transport.Attempts[3]) &&
                result[0].TurnId == baseline.TurnId && result[1].UserMessage == "/compact" &&
                result[1].Execution is { Status: ThreadStatus.Completed, SessionId: CompactAcpComposerFixture.ExactSession },
                "the exact original history survives and the explicitly retried native command is saved once");

            bool IsPinnedCompact(ProviderTurnRequest attempt) => attempt.Prompt == "/compact" &&
                attempt.ConversationOwnerId == thread.ThreadId && attempt.ResumeSessionId == CompactAcpComposerFixture.ExactSession &&
                attempt.RequireExactResume && Equals(typeof(ProviderTurnRequest).GetProperty("ExplicitAcpCompaction")?.GetValue(attempt), true);
            void Send(string text)
            {
                vm.ComposerText = text;
                Pump(90);
                Require(send.IsEffectivelyVisible && send.IsEffectivelyEnabled, "the actual native Composer Send is enabled");
                Click(window!, send);
            }
        }
        finally
        {
            transport.RefusalBarrier?.TrySetResult();
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            root.Delete(recursive: true);
        }

        static void Await(Func<bool> ready, string message)
        {
            for (var i = 0; i < 350 && !ready(); i++) Pump(20);
            Require(ready(), message);
        }
    }

    private sealed class CompactAcpComposerFixture : IStreamingProviderDriver
    {
        internal const string ExactSession = "owned-acp-target";
        internal List<ProviderTurnRequest> Attempts { get; } = [];
        internal bool Allow { get; set; }
        internal TaskCompletionSource? RefusalBarrier { get; set; }
        internal int Writes { get; private set; }
        public ProviderDriverKind Kind => ProviderDriverKind.AcpRegistry;
        public string DisplayName => "Offline fixture ACP";
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No external provider probe belongs in this fixture.");
        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            Attempts.Add(request);
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            if (Attempts.Count > 1)
            {
                if (!Allow)
                {
                    if (RefusalBarrier is { } barrier) await barrier.Task.WaitAsync(ct);
                    if (Enum.TryParse<ProviderResumeRefusal>("AcpCompactUnsupported", out var refusal))
                        yield return new(ProviderStreamEventKind.Error, "Inert target disallows compaction.") { ResumeRefusal = refusal };
                    else yield return new(ProviderStreamEventKind.Error, "No typed target gate.");
                    yield break;
                }
                Writes++;
            }
            yield return new(ProviderStreamEventKind.SessionIdentity, ExactSession);
            yield return new(ProviderStreamEventKind.TextDelta, "Inert ACP response");
            yield return new(ProviderStreamEventKind.Completed, "");
        }
    }
}
