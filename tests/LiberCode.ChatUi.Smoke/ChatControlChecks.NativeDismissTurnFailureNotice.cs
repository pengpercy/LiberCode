using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDismissTurnFailureNotice(bool dark)
    {
        const string error = "Turn failed";
        const string firstRun = "run-a";
        const string laterRun = "run-b";
        const string project = "fixture-error";
        var fixture = Directory.CreateTempSubdirectory("lc-turn-dismissal-");
        var db = Path.Combine(fixture.FullName, "history.sqlite");
        try
        {
            using var store = new SqliteOrchestrationEngine(db);
            var seed = new InMemoryOrchestrationEngine();
            var thread = seed.CreateThread(project, "Fixture", "Notice identity", Selection);
            var other = seed.CreateThread(project, "Fixture", "Another conversation", Selection);
            var first = seed.AppendTurn(thread.ThreadId, "First synthetic failure", "", Selection)
                with { Execution = Failure(firstRun), Notices = [new(TurnNoticeKind.Failed, error)] };
            Require(store.ImportProjectHistory(project, fixture.FullName, new ProjectConfiguration(),
                [thread with { Turns = [first], Status = ThreadStatus.Failed }, other]) == 2,
                "fixture exclusively seeds two threads and one durable failed run");
            var workspace = new MainWindowViewModel(store, staticPreview: true)
            {
                ActiveThread = store.GetThread(thread.ThreadId)
            };
            var window = new MainWindow
            {
                Width = 1040, Height = 900, DataContext = workspace,
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
            };
            window.Show();
            window.Activate();
            try
            {
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                Require(ReferenceEquals(window.DataContext, workspace) &&
                    ReferenceEquals(timeline.DataContext, workspace) &&
                    workspace.Projects.Any(entry => entry.Id == project && !entry.IsRemote && !entry.IsArchived),
                    "fixture owns the mounted main window and exact local project");
                WaitFor(() => VisibleFailure(first.TurnId), "the real timeline mounts the exact durable failed run A");
                Require(SavedFailure(0, firstRun, first.TurnId) && VisibleFailures().Length == 1,
                    "only the first failed notice is present, and its stored detail and run owner match");
                var before = Payload();
                Console.WriteLine("W1095 native preflight: one durable run A with exact Turn failed notice is mounted in the real conversation.");
                try
                {
                    WaitFor(() => Dismiss(first.TurnId) is not null,
                        "W1095 red: the mounted failed run must expose an owned dismiss-notice button.");
                }
                catch (InvalidOperationException)
                {
                    var row = Owned<StackPanel>(first.TurnId)
                        .FirstOrDefault(panel => panel.Name == "DurableTurnNoticeRow");
                    var button = Owned<Button>(first.TurnId)
                        .FirstOrDefault(control => control.Name == "DismissTurnFailureNotice");
                    if (row is not null)
                    {
                        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                        var probe = typeof(MessagesTimeline).GetMethod("TryOwnFailedNotice", flags);
                        var owns = probe?.Invoke(timeline, [row, null]);
                        var attached = typeof(MessagesTimeline).GetField("_attachedView", flags)?.GetValue(timeline);
                        var ownedTurn = row.GetVisualAncestors().OfType<Control>()
                            .Select(control => control.DataContext).OfType<ChatTurnViewModel>().FirstOrDefault();
                        var notice = row.DataContext as TimelineNotice;
                        var ordinal = typeof(TimelineNotice).GetProperty("DurableOrdinal")?.GetValue(notice);
                        var index = ordinal is int value ? value : -1;
                        var durable = ownedTurn?.Record.Notices;
                        var same = durable is not null && (uint)index < (uint)durable.Count &&
                            ReferenceEquals(durable[index], notice?.Notice);
                        Console.WriteLine($"W1095 visibility diagnostic: owner={owns}; attached={attached}; " +
                            $"local={button?.IsVisible}; effective={button?.IsEffectivelyVisible}; row={row.IsEffectivelyVisible}; " +
                            $"turn={ownedTurn is not null}; live={ownedTurn?.IsLive}; current={workspace.ActiveTurns.Any(active => ReferenceEquals(active, ownedTurn))}; " +
                            $"ordinal={ordinal}; same={same}; tree={ReferenceEquals(TopLevel.GetTopLevel(row), window)}.");
                    }
                    throw;
                }

                ClickDismiss(first.TurnId);
                WaitFor(() => !VisibleFailure(first.TurnId) && Dismiss(first.TurnId) is null,
                    "physical dismissal hides only the mounted failed run A");
                Require(Payload() == before && SavedFailure(0, firstRun, first.TurnId),
                    "dismissed presentation never modifies the durable original");

                workspace.ActiveThread = store.GetThread(other.ThreadId);
                WaitFor(() => workspace.ActiveThread?.ThreadId == other.ThreadId && VisibleFailures().Length == 0,
                    "the actual timeline switches to the other stored conversation");
                workspace.ActiveThread = store.GetThread(thread.ThreadId);
                WaitFor(() => workspace.ActiveThread?.ThreadId == thread.ThreadId &&
                    workspace.ActiveTurns.Any(turn => turn.Record.TurnId == first.TurnId) &&
                    Owned<TextBlock>(first.TurnId).Any(block => block.Text == error &&
                        block.DataContext is TimelineNotice { Notice.Kind: TurnNoticeKind.Failed } &&
                        !block.IsEffectivelyVisible),
                    "the first durable failed notice was actually remounted and is still hidden");
                Require(!VisibleFailure(first.TurnId) && Payload() == before,
                    "returning in the same desktop session does not revive dismissed run A");

                var second = store.AppendTurn(thread.ThreadId, "Second synthetic failure", "", Selection,
                    execution: Failure(laterRun));
                // AppendTurn cannot take a legacy TurnNotice fixture. Attach the
                // exact same synthetic notice to this one newly committed B row
                // in the disposable store; neither product action writes history.
                using (var raw = OpenFixture())
                using (var inject = raw.CreateCommand())
                {
                    inject.CommandText = """
                        UPDATE threads
                        SET payload_json = json_set(payload_json, '$.turns[1].notices',
                                                   json_extract(payload_json, '$.turns[0].notices'))
                        WHERE thread_id = $thread AND json_array_length(payload_json,'$.turns') = 2
                          AND json_extract(payload_json, '$.turns[0].turnId') = $first
                          AND json_extract(payload_json, '$.turns[1].turnId') = $second;
                        """;
                    inject.Parameters.AddWithValue("$thread", thread.ThreadId);
                    inject.Parameters.AddWithValue("$first", first.TurnId);
                    inject.Parameters.AddWithValue("$second", second.TurnId);
                    Require(inject.ExecuteNonQuery() == 1, "only the identified synthetic run B receives its fixture notice");
                }
                Require(second.TurnId != first.TurnId && SavedFailure(1, laterRun, second.TurnId),
                    "a distinct later run on the same thread really carries the identical durable notice");
                var afterLaterFixture = Payload();
                workspace.ActiveThread = store.GetThread(thread.ThreadId);
                WaitFor(() => VisibleFailure(second.TurnId),
                    "the real timeline re-renders the identical failure for the distinct later run B");
                Require(VisibleFailures().Length == 1 && !VisibleFailure(first.TurnId) &&
                    SavedFailure(0, firstRun, first.TurnId) && Dismiss(second.TurnId) is not null &&
                    Payload() == afterLaterFixture && store.ReadComposerQueue().Count == 0,
                    "later failure can be dismissed separately, without reviving A, changing history, or sending");
                ClickDismiss(second.TurnId);
                WaitFor(() => !VisibleFailure(second.TurnId) && VisibleFailures().Length == 0,
                    "new run B can be independently dismissed with the actual pointer");
                Require(Payload() == afterLaterFixture && SavedFailure(1, laterRun, second.TurnId),
                    "dismissing the later failure leaves both durable notices exactly intact");
                Console.WriteLine("W1095 native failed notice: dismissed run A stays hidden, identical run B shows, durable history unchanged by either presentation action.");

                IEnumerable<T> Owned<T>(string turnId) where T : Control =>
                    timeline.GetVisualDescendants().OfType<T>().Where(control =>
                        control.GetSelfAndVisualAncestors().OfType<Control>().Any(ancestor =>
                            ancestor.DataContext is ChatTurnViewModel owner && owner.Record.TurnId == turnId));
                IEnumerable<T> VisibleOwned<T>(string turnId) where T : Control =>
                    Owned<T>(turnId).Where(control => control.IsEffectivelyVisible);
                TextBlock[] VisibleFailures() => timeline.GetVisualDescendants().OfType<TextBlock>()
                    .Where(block => block.IsEffectivelyVisible && block.Text == error && block.DataContext is TimelineNotice).ToArray();
                bool VisibleFailure(string turnId) => VisibleOwned<TextBlock>(turnId).Any(block =>
                    block.Text == error && block.DataContext is TimelineNotice { Notice.Kind: TurnNoticeKind.Failed });
                Button? Dismiss(string turnId) => VisibleOwned<Button>(turnId)
                    .SingleOrDefault(button => button.Name == "DismissTurnFailureNotice");

                void ClickDismiss(string turnId)
                {
                    var button = Dismiss(turnId)!;
                    button.BringIntoView();
                    WaitFor(() => window.IsActive && button.IsEffectivelyVisible &&
                        button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                        window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                        "the exact failed-run dismissal control owns the actual pointer target");
                    Click(window, button);
                }

                string Payload()
                {
                    using var connection = OpenFixture();
                    using var read = connection.CreateCommand();
                    read.CommandText = "SELECT payload_json FROM threads WHERE thread_id = $thread;";
                    read.Parameters.AddWithValue("$thread", thread.ThreadId);
                    return (string)read.ExecuteScalar()!;
                }

                bool SavedFailure(int index, string run, string turn) =>
                    store.GetThread(thread.ThreadId)?.Turns.ElementAtOrDefault(index) is { } row &&
                    row.TurnId == turn && row.Execution is { Status: ThreadStatus.Failed } execution &&
                    execution.ApplicationRunId == run &&
                    row.Notices is [{ Kind: TurnNoticeKind.Failed, Detail: error }];
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(workspace, null);
            }
        }
        finally { fixture.Delete(recursive: true); }

        SqliteConnection OpenFixture()
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = db, Mode = SqliteOpenMode.ReadWrite, Pooling = false
            }.ConnectionString);
            connection.Open();
            return connection;
        }
        static TurnExecutionInfo Failure(string run) =>
            new(Selection, null, null, Status: ThreadStatus.Failed, ApplicationRunId: run);
    }
}
