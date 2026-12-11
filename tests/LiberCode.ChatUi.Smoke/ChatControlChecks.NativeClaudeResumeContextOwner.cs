using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeClaudeResumeContextOwner()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var folder = Directory.CreateTempSubdirectory("libercode-context-owner-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(folder.FullName, "fixture.sqlite"));
            var selection = new ModelSelection("claude-context-owner-fixture", ProviderDriverKind.Claude, "fixture-model", "");
            const string project = "context-owner";
            store.WriteSetting("project.location:" + project, folder.FullName);
            var a = store.CreateThread(project, "Fixture", "A has stale native context", selection);
            var b = store.CreateThread(project, "Fixture", "B owns different native context", selection);
            var driver = new ClaudeContextOwnerFixture(a.ThreadId, b.ThreadId);
            var workspace = new MainWindowViewModel(store);
            var type = typeof(MainWindowViewModel);
            var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(workspace)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            drivers[driver.Kind] = driver;
            type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, new ProviderInstanceInfo[]
            {
                new(selection.InstanceId, driver.Kind, "In-process Claude fixture", "", true, true,
                    [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: folder.FullName))
            });
            workspace.ActiveThread = null;
            workspace.ActiveThread = a;

            var window = new MainWindow { Width = 1280, Height = 760, DataContext = workspace };
            try
            {
                window.Show();
                Pump(190);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                Send("Write the initial fixture reply");
                Await(() => !workspace.IsActiveThreadRunning && store.GetThread(a.ThreadId)!.Turns.Count == 1,
                    "A's ordinary fixture turn has been accepted and durably settled");
                var execution = store.GetThread(a.ThreadId)!.Turns.Single().Execution!;
                var contextProperty = execution.GetType().GetProperty("ClaudeContext");
                Require(execution.SessionId == ClaudeContextOwnerFixture.SessionA && execution.NativeSessionConfirmed &&
                    contextProperty?.GetValue(execution) is ClaudeContextSnapshot
                    { NativeSessionId: ClaudeContextOwnerFixture.SessionA, UsedTokens: 293611 },
                    "the real settled turn retains exact typed SDK context, never a billing total");

                const string unsent = "Keep my new draft with the original conversation";
                workspace.ComposerText = unsent;
                Await(OfferVisible, "the current Composer advertises the stale context action for its exact native A");
                var originalButton = KeepFullHistoryButton();
                Require(originalButton.IsEffectivelyVisible && originalButton.IsEffectivelyEnabled &&
                    originalButton.Command is not null && originalButton.CommandParameter is not null,
                    "the visible refusal control owns a visit-specific command parameter");
                var oldCommand = originalButton.Command!;
                var oldParameter = originalButton.CommandParameter!;

                Go(b.ThreadId);
                Require(!OfferVisible(), "another thread under the identical provider does not inherit A's offer");
                Send("Give B its own small native context");
                Await(() => !workspace.IsActiveThreadRunning && store.GetThread(b.ThreadId)!.Turns.Count == 1,
                    "B settles its own exact native session");
                var other = store.GetThread(b.ThreadId)!.Turns.Single().Execution!;
                Require(other.SessionId == ClaudeContextOwnerFixture.SessionB && !OfferVisible(),
                    "B's distinct, below-threshold context has no stale action");

                Go(a.ThreadId);
                Await(OfferVisible, "A can rediscover its own evidence on the new visit");
                if (oldCommand.CanExecute(oldParameter)) oldCommand.Execute(oldParameter);
                Pump(110);
                Require(OfferVisible() && workspace.ComposerText == unsent && driver.Calls == 2,
                    "a command parameter from the previous A visit cannot deny or dispatch on the new A visit");

                Send("Keep the existing context while this fixture is busy");
                Await(() => driver.BusyStarted.Task.IsCompletedSuccessfully && workspace.IsActiveThreadRunning,
                    "a real newly submitted A run is held inside the in-process provider");
                Require(!OfferVisible(), "a stale display cannot overtake the busy original thread");
                Go(b.ThreadId);
                Require(!OfferVisible(), "a late A producer event cannot light up the now-active B");
                Go(a.ThreadId);
                Require(!OfferVisible(), "returning to A while it is still busy also cannot show the offer");
                Go(b.ThreadId);
                driver.ReleaseBusy.TrySetResult();
                Await(() => store.GetThread(a.ThreadId)!.Turns.Count == 2,
                    "the exact late A evidence settles while B is the active conversation");
                Require(workspace.ActiveThread?.ThreadId == b.ThreadId && !OfferVisible(),
                    "a real late A settlement cannot show the hint in B");
                Go(a.ThreadId);
                workspace.ComposerText = unsent;
                Await(OfferVisible, "an idle exact settled context may again offer the scoped action");

                Click(window, KeepFullHistoryButton());
                Require(!OfferVisible() && workspace.ComposerText == unsent && driver.Calls == 3 &&
                    store.GetThread(a.ThreadId)!.Turns.Count == 2 && store.ReadComposerQueue().Count == 0,
                    "real Keep Full History dismisses the offer without altering the draft, sending or enqueueing anything");
                Go(b.ThreadId);
                Require(!OfferVisible(), "the A rejection leaves the unrelated Composer unchanged");
                Go(a.ThreadId);
                Require(!OfferVisible() && workspace.ComposerText == unsent && driver.Calls == 3,
                    "the same remembered A observation stays rejected after another visit");

                bool OfferVisible() => composer.FindControl<Control>("ClaudeResumeCompactionOffer") is { IsEffectivelyVisible: true };
                Button KeepFullHistoryButton() => composer.FindControl<Button>("KeepFullHistoryButton")
                    ?? throw new InvalidOperationException("the resume offer has no genuine refusal control");
                void Send(string text)
                {
                    workspace.ComposerText = text;
                    Pump(80);
                    Require(send.IsEffectivelyEnabled && send.IsEffectivelyVisible, "the ordinary composer send remains usable");
                    Click(window, send);
                }
                void Go(string id)
                {
                    var row = sidebar.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                        button.Classes.Contains("threadRow") && button.DataContext is ThreadRow data && data.Thread.ThreadId == id);
                    Click(window, row, settleMs: 260);
                    Require(workspace.ActiveThread?.ThreadId == id, "a real sidebar click makes the requested native thread current");
                }
            }
            finally
            {
                driver.ReleaseBusy.TrySetResult();
                window.Close();
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { folder.Delete(recursive: true); }

        static void Await(Func<bool> condition, string message)
        {
            for (var elapsed = 0; elapsed < 6000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), message);
        }
    }

    private sealed class ClaudeContextOwnerFixture(string a, string b) : IStreamingProviderDriver
    {
        public const string SessionA = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
        public const string SessionB = "70cd36ea-804c-4d12-aaa1-cee2312067e9";
        private int _calls, _aCalls;
        public int Calls => Volatile.Read(ref _calls);
        public ProviderDriverKind Kind => ProviderDriverKind.Claude;
        public string DisplayName => "In-process native context fixture";
        public TaskCompletionSource BusyStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseBusy { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The fixture never starts or probes a live provider.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            Require(request.Command is null, "ordinary fixture send must not be silently changed into /compact");
            var isA = request.ConversationOwnerId == a;
            Require(isA || request.ConversationOwnerId == b, "only an exact fixture owner may produce a context observation");
            var session = isA ? SessionA : SessionB;
            yield return new(ProviderStreamEventKind.SessionIdentity, session);
            if (isA && Interlocked.Increment(ref _aCalls) == 2)
            {
                Require(request.ResumeSessionId == SessionA, "the busy attempt actually resumes A's exact native identity");
                BusyStarted.TrySetResult();
                await ReleaseBusy.Task.WaitAsync(cancellationToken);
            }

            // Same root assistant payload fields as ClaudeTokenAccountingTests.NativeMainAssistantWindow...
            // Age only the clock; the typed token amount and TTL must come from the real SDK parser.
            var wire = isA
                ? """{"type":"assistant","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8","message":{"content":[],"usage":{"input_tokens":1000000,"output_tokens":999,"cache_creation":{"ephemeral_1h_input_tokens":300,"ephemeral_5m_input_tokens":200},"iterations":[{"type":"message","input_tokens":4,"output_tokens":3},{"type":"message","input_tokens":10,"cache_creation_input_tokens":100000,"cache_read_input_tokens":193000,"output_tokens":601},{"type":"advisor","input_tokens":800000,"output_tokens":800000}]}}}"""
                : """{"type":"assistant","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e9","message":{"content":[],"usage":{"input_tokens":12000,"output_tokens":400}}}""";
            using var json = JsonDocument.Parse(wire);
            var parser = typeof(ClaudeCliDriver).Assembly.GetType("LiberCode.Providers.ClaudeTokenAccounting")!
                .GetMethod("Context", BindingFlags.Static | BindingFlags.NonPublic)!;
            Require(json.RootElement.GetProperty("session_id").GetString() == session,
                "the replay frame matches the acknowledged root SDK session");
            var snapshot = (ClaudeContextSnapshot?)parser.Invoke(null,
                [json.RootElement, session, DateTimeOffset.UtcNow.AddMinutes(-90)]);
            Require(snapshot?.NativeSessionId == session, "typed native parser accepts the exact context fixture");
            yield return new(ProviderStreamEventKind.Completed, "Offline fixture response")
            { ClaudeContext = snapshot };
        }
    }
}
