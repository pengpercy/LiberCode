using System.Reflection;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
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
    internal static void NativeDelegatedRequestAnnouncement(bool attentionStretch = false)
    {
        // Frozen ThreadNotificationCoordinator.badge.browser.test.ts:264, 2d6c90b22d76a833.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "delegated-request-announcement";
        const string title = "Fixture background parent";
        const string english = "Needs approval: " + title;
        const string chinese = "需要审批：" + title;
        const string draft = "Foreground draft that must not send";
        var root = Directory.CreateTempSubdirectory("libercode-child-announcement-");
        try
        {
            using var database = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            database.WriteSetting("providers.enableUpdateChecks", "false");
            database.WriteSetting("providers.configured", "[]");
            database.WriteSetting($"project.location:{project}", root.FullName);
            var parent = database.CreateThread(project, "Fixture", title, Selection);
            var child = database.CreateThread(project, "Fixture", "PRIVATE_CHILD_TITLE", Selection);
            var foreground = database.CreateThread(project, "Fixture", "Foreground editor", Selection);
            database.WriteComposerDraft(foreground.ThreadId, draft);
            var vm = new MainWindowViewModel(database) { ActiveThread = foreground };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var coordinator = Field<DelegationCoordinator>(vm, "_delegations");
            var tasks = Field<Dictionary<string, DelegatedTaskRecord>>(coordinator, "_tasks");
            var live = Field<Dictionary<string, CancellationTokenSource>>(vm, "_liveRuns");
            var pending = Field<Dictionary<string, PendingPreviewAction>>(vm, "_pendingActions");
            using var childRun = new CancellationTokenSource();
            var window = new MainWindow { Width = 1250, Height = 830, DataContext = vm };
            const string taskId = "fixture-delegated-child";
            try
            {
                window.Show();
                window.Activate();
                Pump(170);
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var region = window.FindControl<TextBlock>("BackgroundThreadAnnouncementRegion")!;
                var automation = ControlAutomationPeer.CreatePeerForElement(region)!;
                Require(AutomationProperties.GetLiveSetting(region) == AutomationLiveSetting.Polite &&
                    automation.GetLiveSetting() == AutomationLiveSetting.Polite && !region.Focusable &&
                    vm.ActiveThread?.ThreadId == foreground.ThreadId && (input.IsFocused || input.Focus()),
                    "the mounted native polite live region does not own the local foreground editor");
                var notices = new List<(string EventName, string PeerName)>();
                automation.PropertyChanged += (_, e) =>
                {
                    if (e.Property == AutomationElementIdentifiers.NameProperty &&
                        e.NewValue is string { Length: > 0 } spoken)
                        notices.Add((spoken, automation.GetName()));
                };

                SetLatestTurn(null);
                typeof(MainWindowViewModel).GetMethod("UpdateThreadRows", hidden)!.Invoke(vm, [false]);
                Require(notices.Count == 0 && vm.RecentThreads.Any(row => row.Thread.ThreadId == parent.ThreadId &&
                    !row.HasPendingTitleInput && row.Thread.Turns.Count == 0),
                    "seed the mounted background parent without a pending request or latest turn");

                var a = MakeApproval();
                var b = MakeApproval();
                Require(a.Id != b.Id, "fixture A and B carry independent scoped identities");
                var task = new DelegatedTaskRecord(taskId, parent.ThreadId, child.ThreadId, "PRIVATE_CHILD_TASK",
                    Selection, DelegationIsolation.Shared, null, DelegatedTaskState.Waiting, null,
                    DateTimeOffset.UtcNow, null, PendingApprovalId: a.Id);
                live.Add(child.ThreadId, childRun);
                MountReceipt(task, a);
                Frame();
                WaitFor(() => notices.Count >= 1, "the real native parent row announces child approval A even without a latest turn");
                AssertOnly(1);
                Console.WriteLine("W1123 native preflight: actual delegated-child approval A announced once while the foreground editor stayed focused.");

                SetLatestTurn("fixture-turn-1");
                Frame();
                Pump(120);
                AssertOnly(1);
                SetLatestTurn("fixture-turn-2");
                Frame();
                Pump(120);
                AssertOnly(1);
                Require(vm.Threads.Single(t => t.ThreadId == parent.ThreadId).Turns.Single().TurnId == "fixture-turn-2",
                    "the newest synthetic turn changed while its exact scoped child receipt stayed A");

                // Replace both sides of the scoped receipt before a single normal sidebar frame.
                // There is no product projection of a missing or mismatched receipt between A and B.
                MountReceipt(task with { PendingApprovalId = b.Id }, b);
                Frame();
                Pump(150);
                if (notices.Count == 1)
                    Console.WriteLine("W1123 native old outcome: child approval B remained waiting but inherited A's single announcement.");
                Require(notices.Count == 2,
                    "W1123 red: a different scoped delegated-child receipt must announce once without an intervening empty frame.");
                AssertOnly(2);
                Frame();
                Frame();
                Pump(120);
                AssertOnly(2);
                if (attentionStretch)
                {
                    MountReceipt(task with { PendingApprovalId = a.Id }, a);
                    Frame();
                    Pump(150);
                    if (notices.Count == 3)
                        Console.WriteLine("attention-stretch native old outcome: A was announced again during uninterrupted A-B-A.");
                    Require(notices.Count == 2,
                        "attention-stretch red: actual parent approval A must not repeat before attention ends.");
                    AssertOnly(2);
                    tasks.Remove(taskId);
                    pending.Remove(child.ThreadId);
                    typeof(MainWindowViewModel).GetMethod("UpdateThreadRows", hidden)!.Invoke(vm, [false]);
                    Pump(150);
                    Require(vm.RunningThreads.Single(row => row.Thread.ThreadId == parent.ThreadId) is
                        { IsRunning: true, HasPendingTitleInput: false } &&
                        Field<IReadOnlyDictionary<string, BackgroundThreadAnnouncement.MemoryEntry>>(
                            vm, "_backgroundAnnouncementMemory")[parent.ThreadId] is { Pending: null, RequestId: null },
                        "the same mounted parent now has a genuine non-attention frame");
                    AssertOnly(2);
                    MountReceipt(task with { PendingApprovalId = a.Id }, a);
                    Frame();
                    WaitFor(() => notices.Count >= 3, "the same receipt may announce after a genuine non-attention frame");
                    AssertOnly(3);
                    Console.WriteLine("attention-stretch native final: A-B-A quiet, reset then A announces again.");
                }
                Require(database.GetThread(parent.ThreadId)!.Turns.Count == 0 &&
                    database.GetThread(child.ThreadId)!.Turns.Count == 0 &&
                    database.GetThread(foreground.ThreadId)!.Turns.Count == 0 &&
                    database.ReadComposerDraft(foreground.ThreadId) == draft && database.ReadComposerQueue().Count == 0 &&
                    vm.ActiveThread?.ThreadId == foreground.ThreadId && input.IsFocused && window.IsActive,
                    "synthetic scoped receipt projection opens no provider, sends no turn, and does not change the foreground draft or focus");
                Console.WriteLine("W1123 native delegated request identity: A once, new turn with A quiet, B once, no ownership transfer.");

                ProviderApproval MakeApproval() =>
                    (ProviderApproval)Activator.CreateInstance(typeof(ProviderApproval), hidden, null,
                        ["PRIVATE_TOOL", "PRIVATE_APPROVAL", childRun.Token, TimeSpan.FromMinutes(1)], null)!;
                void MountReceipt(DelegatedTaskRecord receipt, ProviderApproval approval)
                {
                    var action = new PendingPreviewAction(true);
                    typeof(PendingPreviewAction).GetProperty("Approval", hidden)!.SetValue(action, approval);
                    tasks[taskId] = receipt;
                    pending[child.ThreadId] = action;
                }
                void SetLatestTurn(string? turnId)
                {
                    var index = vm.Threads.ToList().FindIndex(t => t.ThreadId == parent.ThreadId);
                    vm.Threads[index] = vm.Threads[index] with
                    {
                        Status = turnId is null ? ThreadStatus.Idle : ThreadStatus.Running,
                        Turns = turnId is null ? [] : [new ChatTurnRecord(turnId, "", "", "Fixture", "Fixture", "",
                            DateTimeOffset.UtcNow.ToString("O"), [], [], Execution:
                            new TurnExecutionInfo(Selection, null, null, Status: ThreadStatus.Running, ApplicationRunId: turnId))]
                    };
                }
                void Frame()
                {
                    typeof(MainWindowViewModel).GetMethod("UpdateThreadRows", hidden)!.Invoke(vm, [false]);
                    Require(vm.RecentThreads.SingleOrDefault(row => row.Thread.ThreadId == parent.ThreadId) is
                        { HasPendingTitleInput: true, IsRunning: true } &&
                        vm.ActiveThread?.ThreadId == foreground.ThreadId && input.IsFocused && window.IsActive,
                        "every real sidebar frame keeps the same local parent pending and the unrelated editor focused");
                }
                void AssertOnly(int count) => Require(notices.Count == count &&
                    notices.All(notice => (notice.EventName is english or chinese) && notice.EventName == notice.PeerName),
                    "the actual Avalonia NameProperty events repeat only for distinct child request identities and expose only parent title");
            }
            finally
            {
                pending.Remove(child.ThreadId);
                tasks.Remove(taskId);
                live.Remove(child.ThreadId);
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }

        static T Field<T>(object owner, string name) => (T)owner.GetType().GetField(name, hidden)!.GetValue(owner)!;
    }
}
