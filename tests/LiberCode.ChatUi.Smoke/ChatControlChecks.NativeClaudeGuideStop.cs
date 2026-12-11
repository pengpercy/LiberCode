using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Controls;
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
    internal static void NativeClaudeGuideStop()
    {
        Verify(read: false);
        Verify(read: true);

        static void Verify(bool read)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            const string prompt = "Start the isolated Claude task.";
            const string guide = "Check the headings before wrapping up.";
            var root = Directory.CreateTempSubdirectory("libercode-claude-guide-stop-");
            try
            {
                var database = Path.Combine(root.FullName, "fixture.sqlite");
                using var store = new SqliteOrchestrationEngine(database);
                var driver = new ClaudeGuideStopFixture(read);
                var selection = new ModelSelection("claude-guide-stop-fixture", driver.Kind, "claude-opus-5-5", "high");
                store.WriteSetting("project.location:claude-guide-stop-fixture", root.FullName);
                var thread = store.CreateThread("claude-guide-stop-fixture", "Fixture", "Stop with a guide", selection);
                var provider = new ProviderInstanceInfo(selection.InstanceId, driver.Kind, "Inert Claude", "", true, true,
                    [new(selection.ModelId, "Fixture model", driver.Kind, ["high"], "high")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName));
                store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                    LiberCodeJsonContext.Default.ListProviderInstanceInfo));
                var vm = new MainWindowViewModel(store);
                var type = typeof(MainWindowViewModel);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(vm)!;
                var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                    .GetField("_drivers", hidden)!.GetValue(router)!;
                drivers[driver.Kind] = driver;
                type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
                typeof(SettingsViewModel).GetMethod("BindComposerPreferences", hidden)!.Invoke(vm.Settings,
                    [new ComposerPreferences(FollowUp: ComposerFollowUp.Steer), (Action<ComposerPreferences>)(_ => { })]);
                vm.ActiveThread = null;
                vm.ActiveThread = thread;
                var window = new MainWindow { Width = 1160, Height = 760, DataContext = vm };
                try
                {
                    window.Show();
                    Pump(140);
                    var composer = window.FindControl<Composer>("ChatComposer")!;
                    vm.ComposerText = prompt;
                    var sent = vm.SendPromptCommand.ExecuteAsync(null);
                    Await(() => sent.IsCompletedSuccessfully && vm.IsActiveThreadRunning && vm.CanSteer && driver.Starts == 1,
                        "the exact inert Claude owner is live");
                    vm.ComposerText = guide;
                    var send = composer.FindControl<Button>("FollowUpSendButton")!;
                    Await(() => send.IsEffectivelyVisible && send.IsEffectivelyEnabled && send.Bounds.Width > 0,
                        "the native Guide button accepts input");
                    Click(window, send);
                    Await(() => driver.Offered.Task.IsCompletedSuccessfully,
                        "the real Guide reached exactly one in-process provider lease");

                    var stop = composer.GetVisualDescendants().OfType<Button>()
                        .Single(button => ReferenceEquals(button.Command, vm.StopPreviewTurnCommand));
                    Await(() => stop.IsEffectivelyVisible && stop.IsEffectivelyEnabled &&
                        stop.CommandParameter is ComposerStopTarget && stop.Bounds.Width > 0,
                        "the real Stop belongs to the exact active turn");
                    Click(window, stop);
                    Await(() => !vm.IsActiveThreadRunning && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                        "the original owned execution settles through SQLite");
                    using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                    var actual = reopened.GetThread(thread.ThreadId)!.Turns.Single();
                    Require(actual.Execution?.ClaudeUnreadGuideAtStop == (read ? null : guide),
                        "only unread Claude Guide is durably identified once after real Stop");
                    int NoticeCount() => window.GetVisualDescendants().OfType<TextBlock>().Count(text =>
                        text.IsEffectivelyVisible && text.Text == guide && text.DataContext is TimelineNotice
                        { Notice.Kind: TurnNoticeKind.ClaudeUnreadGuide });
                    Pump(160);
                    Require(NoticeCount() == (read ? 0 : 1),
                        "the real MainWindow timeline displays the exact unread Guide as plain text without opening work steps");
                    Require(actual.UserMessage == prompt && actual.Execution is { Status: ThreadStatus.Interrupted } &&
                        driver.Offered.Task.Result == guide && driver.Starts == 1 && driver.StopObservations == 1 &&
                        reopened.ReadComposerQueue().Count == 0,
                        "stopping never rewrites the prompt, launches a second turn, or replays the guide");
                }
                finally
                {
                    window.Close();
                    type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }
            finally { root.Delete(recursive: true); }
        }

        static void Await(Func<bool> check, string reason)
        {
            for (var i = 0; i < 350 && !check(); i++) Pump(20);
            Require(check(), reason);
        }
    }

    private sealed class ClaudeGuideStopFixture(bool read) : IStreamingProviderDriver
    {
        private int _starts;
        private int _stops;
        public ProviderDriverKind Kind => ProviderDriverKind.Claude;
        public string DisplayName => "Inert native Guide";
        public int Starts => Volatile.Read(ref _starts);
        public int StopObservations => Volatile.Read(ref _stops);
        public TaskCompletionSource<string> Offered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No external provider may be probed.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _starts);
            var identity = new NativeSteerTurnIdentity(request.NativeSteerRunId!.Value,
                "72d0d246-6235-410c-bead-ed4f64e2e1df", "fixture-turn");
            var expected = new ComposerRunningTurn(request.Selection, request.RuntimeMode, request.InteractionMode);
            var lease = new NativeSteerLease(identity, expected, true, OfferAsync, true, allowsClaudeModelSteer: true);
            var registration = new ProviderNativeSteerRegistration(identity, lease);
            typeof(ProviderNativeSteerRegistration).GetProperty("TakeClaudeUnreadGuideOnExplicitStop")?.SetValue(
                registration, (Func<string?>)(() => Interlocked.Increment(ref _stops) == 1 &&
                    !read && Offered.Task.IsCompletedSuccessfully ? Offered.Task.Result : null));
            request.RegisterNativeSteer!(registration);
            yield return new(ProviderStreamEventKind.SessionIdentity, identity.ThreadId, NativeTurnId: identity.NativeTurnId);
            await Task.Delay(Timeout.Infinite, cancellationToken);

            async ValueTask<NativeSteerReceipt> OfferAsync(NativeSteerRequest offer, CancellationToken token)
            {
                if (!Offered.TrySetResult(offer.Text))
                    throw new InvalidOperationException("Unexpected replay of the Guide.");
                if (read) return new(null, AcceptedSessionId: identity.ThreadId);
                await Task.Delay(Timeout.Infinite, token);
                return new(null);
            }
        }
    }
}
