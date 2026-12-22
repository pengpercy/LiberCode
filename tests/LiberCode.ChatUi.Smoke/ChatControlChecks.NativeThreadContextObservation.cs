using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen apps/web/src/lib/contextWindow.test.ts:113 — measured observation order.
    internal static void NativeThreadContextObservation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "context-observation-fixture";
        const string preference = "threadDetails.recordedDiagnostics.v1";
        const string shared = """{"default":true,"usage":"default","context":"default"}""";
        const string session = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
        const string oldSession = "70cd36ea-804c-4d12-aaa1-cee2312067e9";
        const string nextSession = "70cd36ea-804c-4d12-aaa1-cee2312067ea";
        const string siblingSession = "70cd36ea-804c-4d12-aaa1-cee2312067eb";
        const string draft = "Keep exact own draft";
        const string boundaryDraft = "Keep exact boundary draft";
        const string siblingDraft = "Keep exact sibling draft";
        var newer = DateTimeOffset.Parse("2026-06-20T12:00:00.000Z", CultureInfo.InvariantCulture);
        var stale = DateTimeOffset.Parse("2026-06-20T09:00:00.000Z", CultureInfo.InvariantCulture);
        var reset = DateTimeOffset.Parse("2026-06-20T14:15:00.000Z", CultureInfo.InvariantCulture);
        // Completion ordering disagrees with observation ordering: the stale
        // morning report belongs to a later-finishing turn.
        var noonCompleted = newer.AddMinutes(5);
        var morningCompleted = newer.AddHours(1);
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("repo").FullName;
        var path = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        var previousPath = Environment.GetEnvironmentVariable("PATH");
        MainWindowViewModel? vm = null;
        MainWindow? window = null;
        try
        {
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "",
                "inert fixture disables application updates and Git transport before constructing workspace");
            Environment.SetEnvironmentVariable("PATH", fixture.Root.CreateSubdirectory("empty-bin").FullName);
            using var store = new SqliteOrchestrationEngine(path);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting(preference, shared);
            store.WriteSetting("project.location:" + project, root);
            var selection = new ModelSelection("offline-context-order", ProviderDriverKind.Claude, "inert-details", "");
            var target = store.CreateThread(project, "Fixture", "Exact same-session observation order", selection);
            var boundary = store.CreateThread(project, "Fixture", "Independent native session boundary", selection);
            var sibling = store.CreateThread(project, "Fixture", "Other local thread", selection);
            TurnExecutionInfo Measured(string id, long used, DateTimeOffset observed) =>
                new(selection, null, null, SessionScope: "local", SessionId: id,
                    Status: ThreadStatus.Completed, NativeSessionConfirmed: true)
                    { ClaudeContext = new ClaudeContextSnapshot(id, used, null, observed) };
            var noon = store.AppendTurn(target.ThreadId, "Earlier turn position", "Noon measured answer", selection,
                execution: Measured(session, 300_000, newer) with { ProviderCompletedAt = noonCompleted });
            var neutral = store.AppendTurn(target.ThreadId, "Neutral question", "Neutral answer", selection,
                execution: new(selection, null, null, SessionScope: "local", SessionId: session, NativeSessionConfirmed: true));
            var morning = store.AppendTurn(target.ThreadId, "Later turn position", "Delayed older observation", selection,
                execution: Measured(session, 90_000, stale) with { ProviderCompletedAt = morningCompleted });
            var foreign = store.AppendTurn(target.ThreadId, "Unconfirmed foreign report", "Foreign prose", selection,
                execution: Measured(session, 999_000, newer.AddHours(4)) with
                { ClaudeContext = new ClaudeContextSnapshot(oldSession, 999_000, null, newer.AddHours(4)) });
            var wake = store.AppendTurn(target.ThreadId, "Agent wake", "Wake answer", selection,
                execution: Measured(session, 888_000, newer.AddHours(3)) with { IsAgentWake = true });
            var failed = store.AppendTurn(target.ThreadId, "Independent failure", "Limit receipt", selection,
                execution: new(selection, null, null, Status: ThreadStatus.Failed, SessionScope: "local", SessionId: session,
                    NativeSessionConfirmed: true, UsageLimit: new(reset, "Pacific/Honolulu")));
            var previous = store.AppendTurn(boundary.ThreadId, "Previous native session", "Do not resurrect older session", selection,
                execution: Measured(oldSession, 800_000, newer.AddHours(5)));
            var tieOne = store.AppendTurn(boundary.ThreadId, "Current native session", "First equal-time report", selection,
                execution: Measured(nextSession, 110_000, stale));
            var tieTwo = store.AppendTurn(boundary.ThreadId, "Current native session again", "Latest equal-time report", selection,
                execution: Measured(nextSession, 120_000, stale));
            var separate = store.AppendTurn(sibling.ThreadId, "Other thread", "Other measured answer", selection,
                execution: Measured(siblingSession, 700_000, newer.AddHours(6)));
            store.WriteComposerDraft(target.ThreadId, draft);
            store.WriteComposerDraft(boundary.ThreadId, boundaryDraft);
            store.WriteComposerDraft(sibling.ThreadId, siblingDraft);
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = store.GetThread(boundary.ThreadId);
            vm.IsRightPanelOpen = false;
            vm.IsTerminalOpen = false;
            if (!vm.Projects.Any(item => item.Id == project))
                vm.Projects.Add(new ProjectOption(project, "Context observation fixture", "Local", root));
            window = new MainWindow { Width = 950, Height = 730, DataContext = vm };
            var toolbar = window.FindControl<Button>("ClosedPanelDetailsButton")!;
            var popup = window.FindControl<Popup>("DetailsPopup")!;
            window.Show(); window.Activate();

            Require(reader.GetThread(target.ThreadId)?.Turns is [var a, var b, var c, var f, var w, var u] &&
                a.TurnId == noon.TurnId && a.Execution?.ClaudeContext == noon.Execution?.ClaudeContext &&
                ContextWindowTokens.Measured(a.Execution) == 300_000 && a.Execution!.ClaudeContext!.ObservedAt == newer &&
                b.TurnId == neutral.TurnId && ContextWindowTokens.Measured(b.Execution) is null &&
                c.TurnId == morning.TurnId && c.Execution?.ClaudeContext == morning.Execution?.ClaudeContext &&
                ContextWindowTokens.Measured(c.Execution) == 90_000 && c.Execution!.ClaudeContext!.ObservedAt == stale &&
                a.Execution.SessionId == c.Execution.SessionId && a.Execution.SessionId == session &&
                a.Execution.ProviderCompletedAt == noonCompleted && c.Execution.ProviderCompletedAt == morningCompleted &&
                noonCompleted < morningCompleted && newer > stale &&
                f.TurnId == foreign.TurnId && ContextWindowTokens.Measured(f.Execution) is null &&
                w.TurnId == wake.TurnId && w.Execution is { IsAgentWake: true } && ContextWindowTokens.Measured(w.Execution) == 888_000 &&
                u.TurnId == failed.TurnId && u.Execution?.UsageLimit?.ResetAt == reset && Unchanged(),
                "actual SQLite re-read confirms exact typed same-session reports in reverse observation order, neutral and invalid records");

            var details = Open(boundary.ThreadId);
            WaitFor(() => ContextMatches(ActualContext(details), 120_000),
                "same-time later turn wins inside the newest distinct native session; old-session timestamp cannot resurrect");
            Close();
            vm.ActiveThread = store.GetThread(sibling.ThreadId);
            details = Open(sibling.ThreadId);
            WaitFor(() => ContextMatches(ActualContext(details), 700_000),
                "unrelated local thread shows only its exact typed measurement");
            Close();
            vm.ActiveThread = store.GetThread(target.ThreadId);
            details = Open(target.ThreadId);
            var actual = details.FindControl<TextBlock>("ThreadDetailsContextSnapshot")!;
            var usage = details.FindControl<TextBlock>("ThreadDetailsUsageSnapshot")!;
            var resetLabel = reset.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            bool UsageMatches(string? label) => label == "最近记录的限额 · 重置时间 " + resetLabel ||
                label == "Last recorded limit · reset time " + resetLabel;
            WaitFor(() => actual.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(actual.Text) &&
                usage.IsEffectivelyVisible && UsageMatches(usage.Text) && vm.ActiveThread?.ThreadId == target.ThreadId,
                "actual same-owner native Details mounts both context and independent limit receipt");
            Require(Unchanged() && reader.GetThread(boundary.ThreadId)?.Turns is [var p, var t1, var t2] &&
                p.TurnId == previous.TurnId && t1.TurnId == tieOne.TurnId && t2.TurnId == tieTwo.TurnId &&
                p.Execution?.ClaudeContext?.ObservedAt == newer.AddHours(5) &&
                t1.Execution?.ClaudeContext?.ObservedAt == stale && t2.Execution?.ClaudeContext?.ObservedAt == stale &&
                reader.GetThread(sibling.ThreadId)?.Turns is [var s] && s.TurnId == separate.TurnId,
                "exact independent session and sibling rows remain immutable");
            Console.WriteLine("native context observation preflight: SQLite same-session 300k noon then neutral then 90k morning with later completion, real Details mounted, session/peer and usage guards");
            if (ContextMatches(ActualContext(details), 90_000))
                Console.WriteLine("native context observation old outcome: mounted local Details shows stale 90k morning observation from later turn position");
            Require(ContextMatches(ActualContext(details), 300_000) && ContextMatches(vm.RecordedThreadContext, 300_000),
                "native context observation red: mounted local Details must prefer the same-session 300k noon observation over later-position 90k morning");
            Require(UsageMatches(usage.Text) && Unchanged(), "measured choice leaves independent limit and durable evidence unchanged");
            Close();
            details = Open(target.ThreadId);
            WaitFor(() => ContextMatches(ActualContext(details), 300_000),
                "reopening exact same native session retains newest observed value");
            Require(Unchanged(), "reading diagnostics never mutates drafts, queue, turns or preferences");
            Console.WriteLine("native context observation accepted: newest same-session timestamp, stable tie and session isolation, neutral/foreign/wake ignored, usage retained");

            static bool ContextMatches(string? text, long count)
            {
                var value = ContextWindowTokens.Format(count, CultureInfo.InvariantCulture);
                return text == $"上下文窗口：已记录 {value} 个令牌" || text == $"Context window: recorded {value} tokens";
            }
            static string? ActualContext(ThreadDetails details) =>
                details.FindControl<TextBlock>("ThreadDetailsContextSnapshot") is { IsEffectivelyVisible: true } label ? label.Text : null;
            bool Unchanged() =>
                reader.ReadSetting(preference) == shared && reader.ReadSetting("providers.enableUpdateChecks") == "false" &&
                reader.ReadSetting("providers.configured") == "[]" && reader.ReadSetting("project.location:" + project) == root &&
                reader.ReadComposerDraft(target.ThreadId) == draft && reader.ReadComposerDraft(boundary.ThreadId) == boundaryDraft &&
                reader.ReadComposerDraft(sibling.ThreadId) == siblingDraft && reader.ReadComposerQueue().Count == 0 &&
                Exact(target.ThreadId, [noon, neutral, morning, foreign, wake, failed]) &&
                Exact(boundary.ThreadId, [previous, tieOne, tieTwo]) && Exact(sibling.ThreadId, [separate]);
            bool Exact(string threadId, ChatTurnRecord[] expected)
            {
                var actual = reader.GetThread(threadId)?.Turns;
                return actual is not null && actual.Count == expected.Length &&
                    actual.Zip(expected).All(pair => pair.First.TurnId == pair.Second.TurnId &&
                        pair.First.UserMessage == pair.Second.UserMessage && pair.First.AssistantMarkdown == pair.Second.AssistantMarkdown &&
                        pair.First.Execution?.ClaudeContext == pair.Second.Execution?.ClaudeContext &&
                        pair.First.Execution?.ProviderCompletedAt == pair.Second.Execution?.ProviderCompletedAt &&
                        pair.First.Execution?.UsageLimit == pair.Second.Execution?.UsageLimit);
            }
            ThreadDetails Open(string id)
            {
                WaitFor(() => window.IsActive && !popup.IsOpen && toolbar.IsEffectivelyVisible && toolbar.Bounds.Width > 0 &&
                    vm.ActiveThread?.ThreadId == id && vm.CanConfigureRecordedThreadDetails,
                    "native narrow Details button owns exact current local session");
                PhysicalToolbar();
                WaitFor(() => popup.IsOpen && popup.Child is ThreadDetails { IsEffectivelyVisible: true },
                    "physical click mounts real Details popup");
                return (ThreadDetails)popup.Child!;
            }
            void Close()
            {
                Click(window, toolbar);
                WaitFor(() => !popup.IsOpen, "physical Details close");
            }
            void PhysicalToolbar()
            {
                Point? point = null;
                WaitFor(() => toolbar.TranslatePoint(new Point(toolbar.Bounds.Width / 2, toolbar.Bounds.Height / 2), window)
                    is { } sample && window.InputHitTest(sample) is Visual hit &&
                    (ReferenceEquals(hit, toolbar) || toolbar.IsVisualAncestorOf(hit)) && (point = sample) is not null,
                    "actual owned toolbar control physical hit");
                window.MouseMove(point!.Value);
                window.MouseDown(point.Value, MouseButton.Left);
                window.MouseUp(point.Value, MouseButton.Left);
                Pump(100);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            Environment.SetEnvironmentVariable("PATH", previousPath);
        }
    }
}
