using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen T3 RestartBackgroundNote.test.ts:47.
    private static void RestartNativeWorkFollowsExactProvider()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string lostTitle = "Synthetic interrupted native background work";
        const string lostId = "restart-fixture-task";
        const string nativeClaude = "claude-fixture-exact";
        var root = Directory.CreateTempSubdirectory("libercode-native-restart-note-");
        string[] authOverrides = ["ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "CLAUDE_CODE_OAUTH_TOKEN",
            "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY", "AWS_ACCESS_KEY_ID",
            "AWS_PROFILE", "AWS_WEB_IDENTITY_TOKEN_FILE", "GOOGLE_APPLICATION_CREDENTIALS"];
        var saved = authOverrides.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        var type = typeof(MainWindowViewModel);
        try
        {
            foreach (var key in authOverrides) Environment.SetEnvironmentVariable(key, null);
            var file = Path.Combine(root.FullName, "fixture.db");
            var claude = new ModelSelection("restart-fixture-claude", ProviderDriverKind.Claude, "fixture-claude", "");
            var codex = new ModelSelection("restart-fixture-codex", ProviderDriverKind.Codex, "fixture-codex", "");
            var profile = root.CreateSubdirectory("fixture-claude-home").FullName;
            var secrets = new ProviderSecrets(root.CreateSubdirectory("fixture-credentials").FullName);
            secrets.Write(claude.InstanceId, "inert-fixture-key");
            ProviderInstanceInfo[] providers =
            [
                new(claude.InstanceId, claude.Driver, "Fixture Claude", "", true, true,
                    [new(claude.ModelId, "Fixture Claude model", claude.Driver, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: profile)),
                new(codex.InstanceId, codex.Driver, "Fixture Codex", "", true, true,
                    [new(codex.ModelId, "Fixture Codex model", codex.Driver, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.CreateSubdirectory("codex-home").FullName))
            ];
            var recorded = new List<(ProviderDriverKind Driver, string? Session, string Prompt)>();
            string threadId;
            using (var store = new SqliteOrchestrationEngine(file))
            {
                store.WriteSetting("project.location:restart-fixture", root.FullName);
                threadId = store.CreateThread("restart-fixture", "Local fixture", "Restart background work", claude).ThreadId;
                var vm = Open(store, threadId);
                try { Send(vm, store, "prepare native session", 1); }
                finally { Close(vm); }
                var anchor = store.GetThread(threadId)!.Turns.Single().Execution!;
                Require(anchor is { NativeSessionConfirmed: true, SessionId: nativeClaude, SessionScope.Length: > 0 },
                    "the real first fake provider turn persisted the exact Claude anchor");
                var task = new DelegatedTaskRecord(lostId, threadId, null, lostTitle, claude, DelegationIsolation.Shared,
                    null, DelegatedTaskState.Running, null, DateTimeOffset.UtcNow, null,
                    ParentRunId: anchor.ApplicationRunId, IsNative: true);
                var record = typeof(DelegatedTaskRecord);
                record.GetProperty("RestartNoticeNativeScope")?.SetValue(task, anchor.SessionScope);
                record.GetProperty("RestartNoticeNativeSession")?.SetValue(task, nativeClaude);
                var write = typeof(SqliteOrchestrationEngine).GetMethod("WriteDelegatedTask", hidden)!;
                write.Invoke(store, [task, true]);
                var unrelated = new DelegatedTaskRecord("unproven-fixture", threadId, null, "Never send the unproven task",
                    claude, DelegationIsolation.Shared, null, DelegatedTaskState.Running, null, DateTimeOffset.UtcNow, null,
                    IsNative: true);
                write.Invoke(store, [unrelated, true]);
            }

            using (var reopened = new SqliteOrchestrationEngine(file))
            {
                var active = Open(reopened, threadId);
                var composer = new Composer { DataContext = active };
                var window = new Window { Width = 960, Height = 500, Content = composer };
                window.Show();
                try
                {
                    Pump(150);
                    Require(recorded.Count == 1, "opening the recovered workspace starts no background provider work");
                    Pick(codex);
                    Send(active, reopened, "other provider request", 2);
                    Require(recorded[1].Driver == ProviderDriverKind.Codex && !recorded[1].Prompt.Contains(lostTitle, StringComparison.Ordinal),
                        "another provider must not receive the original native background note");
                    Pick(claude);
                    Send(active, reopened, "return to original provider", 3);
                    Require(recorded[2].Driver == ProviderDriverKind.Claude && recorded[2].Session == nativeClaude &&
                        recorded[2].Prompt.Contains(lostTitle, StringComparison.Ordinal) &&
                        !recorded[2].Prompt.Contains("Never send the unproven task", StringComparison.Ordinal),
                        "Returning to the exact original native thread includes its interrupted background work once.");
                    var turns = reopened.GetThread(threadId)!.Turns;
                    Require(turns[2].Execution?.DeliveredTaskIds?.SequenceEqual([lostId]) == true,
                        "the successful matching provider turn consumes the note in its durable receipt");
                    Send(active, reopened, "next original provider request", 4);
                    Require(recorded.Count == 4 && recorded[3].Session == nativeClaude &&
                        !recorded[3].Prompt.Contains(lostTitle, StringComparison.Ordinal),
                        "a later turn in the same provider does not repeat the acknowledged note");

                    void Pick(ModelSelection target)
                    {
                        active.ModelSearch = target.ModelId;
                        var row = active.PickerModels.Single(item => item.Model.Id == target.ModelId && item.IsSelectable);
                        active.SelectModelCommand.Execute(row);
                        active.ModelSearch = "";
                    }
                }
                finally { window.Close(); Close(active); }
            }

            // Close both the active view model and its SQLite engine before
            // reopening. This cannot pass using an in-memory delivered flag.
            using (var afterReceipt = new SqliteOrchestrationEngine(file))
            {
                var stored = afterReceipt.GetThread(threadId)!;
                Require(stored.Turns[2].Execution?.DeliveredTaskIds?.SequenceEqual([lostId]) == true,
                    "the successful delivery receipt survives closing the app and reopening its database");
                var restarted = Open(afterReceipt, threadId);
                try
                {
                    Pump(120);
                    Require(recorded.Count == 4, "reopening after the receipt starts no provider work");
                    Send(restarted, afterReceipt, "return after a second restart", 5);
                    Require(recorded.Count == 5 && recorded[4].Driver == ProviderDriverKind.Claude &&
                        recorded[4].Session == nativeClaude && !recorded[4].Prompt.Contains(lostTitle, StringComparison.Ordinal),
                        "the exact same provider session does not repeat the consumed note after a second restart");
                }
                finally { Close(restarted); }
            }

            MainWindowViewModel Open(SqliteOrchestrationEngine store, string id)
            {
                var vm = new MainWindowViewModel(store);
                type.GetField("_providerSecrets", hidden)!.SetValue(vm, secrets);
                type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, providers);
                var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(vm)!;
                var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                    .GetField("_drivers", hidden)!.GetValue(router)!;
                drivers[ProviderDriverKind.Claude] = new RestartNoticeDriver(ProviderDriverKind.Claude, nativeClaude, recorded);
                drivers[ProviderDriverKind.Codex] = new RestartNoticeDriver(ProviderDriverKind.Codex, "codex-fixture-other", recorded);
                vm.ActiveThread = null;
                vm.ActiveThread = store.GetThread(id);
                return vm;
            }

            void Close(MainWindowViewModel vm) => type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
        finally
        {
            foreach (var (key, value) in saved) Environment.SetEnvironmentVariable(key, value);
            root.Delete(recursive: true);
        }

        static void Send(MainWindowViewModel vm, SqliteOrchestrationEngine store, string text, int count)
        {
            var id = vm.ActiveThread!.ThreadId;
            vm.ComposerText = text;
            var send = vm.SendPromptCommand.ExecuteAsync(null);
            bool Done() => send.IsCompletedSuccessfully && !vm.IsActiveThreadRunning && store.GetThread(id)!.Turns.Count == count;
            for (var elapsed = 0; !Done() && elapsed < 8000; elapsed += 20) Pump(20);
            Require(Done() && store.GetThread(id)!.Turns[^1].Execution?.Status == ThreadStatus.Completed,
                "the actual composer dispatch completed through the local fake provider");
        }
    }

    private sealed class RestartNoticeDriver(ProviderDriverKind kind, string nativeId,
        List<(ProviderDriverKind Driver, string? Session, string Prompt)> recorded) : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => kind;
        public string DisplayName => "In-process restart fixture";
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The fake provider never probes or launches a service.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            recorded.Add((Kind, request.ResumeSessionId, request.Prompt));
            await Task.Yield();
            yield return new(ProviderStreamEventKind.SessionIdentity, nativeId);
            yield return new(ProviderStreamEventKind.Completed, "Offline fixture result");
        }
    }
}
