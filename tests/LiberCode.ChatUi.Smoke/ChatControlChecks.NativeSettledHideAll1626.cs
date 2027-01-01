using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen threadFeed.test.ts:1626, only the ordinary settled local tool
    // visibility slice. A static local synthetic SQLite preview never
    // opens a provider, inspects a checkout or starts an actual task.
    internal static void NativeSettledHideAll1626()
    {
        const string prompt = "user";
        const string final = "final";
        const string successKey = "client.composer.hideSuccessfulTools";
        // Proposed exact label/key for the separate default-OFF slice.
        const string hideAllName = "隐藏已结束的普通工具调用";
        const string hideAllKey = "client.composer.hideAllSettledTools";
        var start = new DateTimeOffset(2026, 6, 20, 0, 0, 1, TimeSpan.Zero);
        using var temp = new TempInspectorFindDirectory();
        var database = Path.Combine(temp.Root.FullName, "settled-visibility.sqlite");
        using var db = new SqliteOrchestrationEngine(database);
        db.WriteSetting("providers.configured", "[]");
        db.WriteSetting("providers.enableUpdateChecks", "false");
        // Real registered synthetic local metadata; remove only the newly
        // created empty fixture path before static desktop projection.
        // This provides an exact local owner without any checkout access.
        var projectId = Guid.NewGuid().ToString("N");
        var priorCheckout = temp.Root.CreateSubdirectory("registered-local-1626");
        var location = priorCheckout.FullName;
        Require(db.TryRegisterLocalProject(projectId, location, out _), "register isolated synthetic local owner");
        var localConfig = new ProjectConfiguration { RemoteHost = "" }.Serialize();
        db.WriteSetting(ProjectConfiguration.SettingKey(projectId), localConfig);
        priorCheckout.Delete();
        var thread = db.CreateThread(projectId, "Fixture", "Frozen ordinary result", Selection);
        var passed = new TurnActivityItem("passed", ActivityKind.Command, "vp check", "vp check",
            start.AddSeconds(2).ToString("O"), CommandOutput: "ok", Lifecycle: TurnActivityLifecycle.Completed)
            { CommandExitCode = 0 };
        var failed = passed with { Id = "failed", Timestamp = start.AddSeconds(3).ToString("O"),
            CommandOutput = "synthetic failure", Lifecycle = TurnActivityLifecycle.Failed, CommandExitCode = 3 };
        var step = new TurnProgressMessage(0, "step", start.AddSeconds(1).ToString("O"));
        var stored = db.AppendTurn(thread.ThreadId, prompt, final, Selection, [passed, failed],
            execution: new(Selection, null, null, Status: ThreadStatus.Completed, ApplicationRunId: "run-1"),
            workLog: new(start.ToString("O"), 4000, [step], final,
                AssistantUpdatedAt: start.AddSeconds(4).ToString("O")));
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);

        var vm = new MainWindowViewModel(db, staticPreview: true);
        vm.Settings.StopProviderBackgroundRefresh();
        // The existing static-preview preference adapter is intentionally bound
        // to ONLY this disposable SQLite store, with its real settings rows and
        // real preference persistence API. The scheduler scrim receives an inert
        // closed presentation model; no delegate is ever invoked.
        vm.Settings.ScheduledTasks = new ScheduledTasksPageViewModel(() => throw new InvalidOperationException(),
            () => [], () => [], _ => [], _ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException(), _ => false);
        var writes = 0;
        vm.Settings.BindComposerPreferences(ComposerPreferences.Read(db.ReadSetting), preferences =>
        {
            writes++;
            db.WriteSettings(preferences.StorageEntries());
        });
        vm.Settings.InitializeHideAllSettledTools(db);
        vm.ActiveThread = db.GetThread(thread.ThreadId);
        var turn = vm.ActiveTurns.Single();
        var originalRows = turn.VisibleActivities.ToArray();
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 1000, Height = 820, Content = timeline };
        SettingsWindow? settingsWindow = null;
        try
        {
            window.Show();
            window.Activate();
            WaitFor(() => timeline.GetVisualDescendants().OfType<TurnWorkLogView>().Any(view =>
                            ReferenceEquals(view.DataContext, turn) && view.IsEffectivelyVisible) &&
                        Bodies().SequenceEqual([final]), "actual completed turn has mounted final and ordinary work fold");
            Require(vm.IsStaticPreview && !vm.IsImportedPreview && vm.Providers.Count == 0 &&
                RegisteredLocalOwner() && observer.ReadComposerQueue().Count == 0 &&
                turn.Record.Execution is { Status: ThreadStatus.Completed } && !turn.IsLive && turn.ShowWorkHeader &&
                !turn.ShowWorkDetails && writes == 0 && observer.ReadSetting(successKey) is null &&
                observer.ReadSetting(hideAllKey) is null && HistoryIntact(),
                "initial synthetic workspace has no provider, pending work or enabled visibility filter");
            var log = timeline.GetVisualDescendants().OfType<TurnWorkLogView>().Single(view => ReferenceEquals(view.DataContext, turn));
            var header = log.FindControl<Button>("TurnWorkHeader")!;
            Press(window, header, "actual ordinary work header");
            WaitFor(() => turn.ShowWorkDetails && timeline.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader")),
                "physical ordinary work expansion produces its actual command group");
            var group = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader"));
            Press(window, group, "actual ordinary command group");
            WaitFor(() => VisibleSteps().SequenceEqual(["passed", "failed"]),
                "both exact frozen ordinary tool rows mounted");
            CheckRows("passed", "failed");
            Console.WriteLine("Native settled hide-all 1626 preflight: exact frozen user, step, successful and failed command rows, final; original default retains both.");

            vm.Settings.OpenPage("Chat");
            settingsWindow = new SettingsWindow { Width = 1100, Height = 900, DataContext = vm.Settings };
            settingsWindow.Show();
            settingsWindow.Activate();
            var currentWindow = settingsWindow;
            ToggleSwitch? successToggle = null;
            WaitFor(() =>
            {
                successToggle = currentWindow.GetVisualDescendants().OfType<ToggleSwitch>().SingleOrDefault(toggle =>
                    toggle.IsEffectivelyVisible && toggle.IsEffectivelyEnabled &&
                    toggle.DataContext is SettingRowViewModel { Name: "隐藏成功的工具调用" });
                return successToggle is { Bounds.Width: > 0, Bounds.Height: > 0 };
            }, "actual existing hide-successful Chat settings switch");
            var successful = successToggle!;
            Require(successful.IsChecked == false && writes == 0 &&
                !currentWindow.FindControl<Grid>("ScheduledEditorOverlay")!.IsEffectivelyVisible,
                "existing successful-tools filter is explicitly default-off in real Chat settings");
            Press(currentWindow, successful, "actual existing hide-successful switch");
            WaitFor(() => successful.IsChecked == true && observer.ReadSetting(successKey) == "true" &&
                VisibleSteps().SequenceEqual(["failed"]), "real successful-only filter saved and retains failed tool");
            Require(writes == 1 && observer.ReadSetting(hideAllKey) is null, "existing preference writes only its own previously supported scope");
            CheckRows("failed");
            Console.WriteLine("Native settled hide-all 1626 controls: physical existing Hide successful preserves step, failed row and final; raw history and separate opt-in remain unchanged.");

            ToggleSwitch? hideAll = null;
            WaitFor(() =>
            {
                hideAll = currentWindow.GetVisualDescendants().OfType<ToggleSwitch>().SingleOrDefault(toggle =>
                    toggle.IsEffectivelyVisible && toggle.IsEffectivelyEnabled &&
                    toggle.DataContext is SettingRowViewModel { Name: hideAllName });
                return hideAll is { Bounds.Width: > 0, Bounds.Height: > 0 };
            }, "actual independent ordinary settled-tools preference available");
            Require(hideAll is { IsChecked: false } && !vm.Settings.HideAllSettledTools &&
                observer.ReadSetting(hideAllKey) is null && HistoryIntact(),
                "Native settled hide-all 1626 regression: explicit default-off ordinary settled hide-all setting is missing");

            // A different window changes an older composer preference after
            // this settings instance opened. The new setting must not rewrite
            // that stale bundle or the existing successful-only preference.
            const string peerKey = "client.composer.showEffort";
            observer.WriteSetting(peerKey, "false");
            Press(currentWindow, hideAll!, "actual independent Hide settled tool details switch");
            WaitFor(() => hideAll!.IsChecked == true && vm.Settings.HideAllSettledTools &&
                observer.ReadSetting(hideAllKey) == "true",
                "explicit physical opt-in persisted exact independent preference");
            Require(writes == 1 && observer.ReadSetting(successKey) == "true" &&
                observer.ReadSetting(peerKey) == "false" && HistoryIntact() &&
                VisibleSteps().SequenceEqual(["failed"]),
                "independent opt-in retains peer preference and does not hide an already-open work region");
            Console.WriteLine("Native settled hide-all 1626 opt-in: actual separate switch saved true without rewriting peer or successful-only preference; current open work retained.");

            ReportProjection("before close");
            Press(window, header, "actual close ordinary work region after opt-in");
            WaitFor(() => !turn.ShowWorkDetails && VisibleSteps().Length == 0,
                "actual physical close retires current open details");
            ReportProjection("after close");
            Press(window, header, "actual reopen ordinary work region under opt-in");
            try
            {
                WaitFor(() => turn.ShowWorkDetails && VisibleSteps().Length == 0 &&
                    turn.PresentedWorkRows.OfType<TurnActivityGroupViewModel>().Count() == 0 &&
                    Bodies().SequenceEqual([step.Markdown, final]),
                    "explicit hide-all produces exact passive progress and final without tool rows");
            }
            finally { ReportProjection("after reopen"); }

            void ReportProjection(string phase)
            {
                var current = vm.ActiveThread;
                var freshProof = current is not null && db.IsOwnedLocalSettledToolVisibility(current, turn.Record);
                var summary = log.FindControl<TextBlock>("HiddenSettledToolFailureSummary");
                Console.WriteLine($"Native settled hide-all 1626 diagnostic {phase}: " +
                    $"same-owner={current?.ThreadId == thread.ThreadId}; " +
                    $"same-model={vm.ActiveTurns.Any(candidate => ReferenceEquals(candidate, turn))}; " +
                    $"record-ref={current?.Turns.Any(candidate => ReferenceEquals(candidate, turn.Record))}; " +
                    $"strict-eligible={turn.CanAdmitOwnedSettledToolVisibility(thread.ThreadId)}; observed-eligible={turn.CanObserveOwnedSettledToolVisibility(thread.ThreadId)}; " +
                    $"activity-refs=[{string.Join(",", turn.VisibleActivities.Zip(turn.Record.Activities, (row, item) => ReferenceEquals(row.Item, item)))}]; " +
                    $"activity-values=[{string.Join(",", turn.VisibleActivities.Zip(turn.Record.Activities, (row, item) => row.Item == item))}]; " +
                    $"owned={turn.HasOwnedSettledToolVisibility(thread.ThreadId)}; fresh-proof={freshProof}; " +
                    $"setting={vm.Settings.HideAllSettledTools}/{observer.ReadSetting(hideAllKey)}; " +
                    $"visit={timeline.LiveMarkdownDisclosureVisit(turn)}; " +
                    $"header-owner={ReferenceEquals(header.DataContext, turn)}; " +
                    $"header-visible={header.IsEffectivelyVisible}; " +
                    $"top-level={ReferenceEquals(TopLevel.GetTopLevel(log), window)}; " +
                    $"expanded={turn.IsWorkExpanded}; details={turn.ShowWorkDetails}; " +
                    $"count={turn.HiddenSettledToolFailureCount}; summary-visible={summary?.IsEffectivelyVisible}; " +
                    $"rows=[{string.Join(",", turn.PresentedWorkRows.Select(item => item.GetType().Name))}]; " +
                    $"steps=[{string.Join(",", VisibleSteps())}]; bodies=[{string.Join("|", Bodies())}]");
            }
            var failureSummary = log.FindControl<TextBlock>("HiddenSettledToolFailureSummary");
            Require(failureSummary is { IsEffectivelyVisible: true } &&
                turn.HiddenSettledToolFailureCount == 1 && turn.ShowHiddenSettledToolFailureSummary &&
                failureSummary.Text == turn.HiddenSettledToolFailureSummary &&
                (failureSummary.Text is "1 failed command hidden" or "已隐藏 1 个失败命令") &&
                turn.VisibleActivities.SequenceEqual(originalRows) && HistoryIntact() &&
                turn.PresentedWorkRows.OfType<TurnProgressViewModel>().Single().Message == step,
                "failure summary remains visible independently of hidden tool rows and immutable history");
            Console.WriteLine("Native settled hide-all 1626 projection: actual fold re-open hides both terminal ordinary command rows, preserves exact failure summary, progress, final and raw history.");

            Press(currentWindow, hideAll!, "actual independent Hide settled tool details OFF");
            WaitFor(() => hideAll!.IsChecked == false && !vm.Settings.HideAllSettledTools &&
                observer.ReadSetting(hideAllKey) == "false" && VisibleSteps().SequenceEqual(["failed"]),
                "explicit OFF restores ordinary successful-only filter");
            Require(writes == 1 && observer.ReadSetting(peerKey) == "false" &&
                observer.ReadSetting(successKey) == "true" && HistoryIntact() &&
                !failureSummary!.IsEffectivelyVisible && turn.HiddenSettledToolFailureCount == 0 &&
                !turn.ShowHiddenSettledToolFailureSummary,
                "independent OFF retires summary and does not overwrite peer setting");
            CheckRows("failed");
            Console.WriteLine("Native settled hide-all 1626 off: physical OFF restores failed-only row, preserves raw source and peer preference.");

            // Real mounted A→B→A owner change via the existing ActiveThread
            // route, not a sidebar click. A fresh close/re-open first proves
            // the admitted A receipt is active before visiting an inert B.
            Press(currentWindow, hideAll!, "actual independent preference ON for owner revisit");
            WaitFor(() => hideAll!.IsChecked == true && vm.Settings.HideAllSettledTools &&
                observer.ReadSetting(hideAllKey) == "true", "actual opt-in before owner revisit");
            Press(window, header, "actual close work before owner revisit");
            WaitFor(() => !turn.ShowWorkDetails && turn.HiddenSettledToolFailureCount == 1,
                "actual work close applies current owner receipt before revisit");
            Press(window, header, "actual reopen hidden work before owner revisit");
            WaitFor(() => turn.ShowWorkDetails && VisibleSteps().Length == 0 &&
                turn.HiddenSettledToolFailureCount == 1, "A genuinely hides both tool rows before leaving");
            var departing = turn;
            var other = db.CreateThread(projectId, "Fixture", "Inert second owner", Selection);
            vm.ActiveThread = db.GetThread(other.ThreadId);
            Require(departing.HiddenSettledToolFailureCount == 0 &&
                !departing.ShowHiddenSettledToolFailureSummary,
                "actual owner change synchronously retires prior A visibility receipt");
            WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && vm.ActiveTurns.Count == 0 &&
                !timeline.GetVisualDescendants().OfType<TurnWorkLogView>().Any(view =>
                    view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, departing)),
                "actual second owner is mounted without A work rows");
            observer.WriteSetting(hideAllKey, "false");
            Require(vm.Settings.HideAllSettledTools && observer.ReadSetting(hideAllKey) == "false",
                "peer OFF deliberately leaves this window's already-open settings editor stale");
            vm.ActiveThread = db.GetThread(thread.ThreadId);
            WaitFor(() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ActiveTurns.Count == 1 &&
                timeline.GetVisualDescendants().OfType<TurnWorkLogView>().Any(view =>
                    view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, vm.ActiveTurns.Single())),
                "actual A owner and work region remounted");
            turn = vm.ActiveTurns.Single();
            if (!ReferenceEquals(turn, departing)) originalRows = turn.VisibleActivities.ToArray();
            log = timeline.GetVisualDescendants().OfType<TurnWorkLogView>().Single(view =>
                view.IsEffectivelyVisible && ReferenceEquals(view.DataContext, turn));
            header = log.FindControl<Button>("TurnWorkHeader")!;
            Require(vm.Settings.HideAllSettledTools && hideAll!.IsChecked == true &&
                turn.HiddenSettledToolFailureCount == 0 && !turn.ShowHiddenSettledToolFailureSummary &&
                observer.ReadSetting(hideAllKey) == "false" && HistoryIntact() &&
                observer.GetThread(other.ThreadId) is { Turns.Count: 0, ProjectId: var otherProject } &&
                otherProject == projectId,
                "stale cached ON never re-admits ownership once peer persisted OFF");
            if (!turn.ShowWorkDetails)
                Press(window, header, "actual expand ordinary A region after peer OFF");
            WaitFor(() => turn.ShowWorkDetails && timeline.GetVisualDescendants().OfType<Button>().Any(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader")),
                "ordinary A failed-tool group is available after peer OFF");
            if (VisibleSteps().Length == 0)
            {
                var freshGroup = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader"));
                Press(window, freshGroup, "actual expand ordinary A command group after peer OFF");
            }
            WaitFor(() => VisibleSteps().SequenceEqual(["failed"]),
                "actual A failed tool stays available after peer OFF despite stale cached ON");
            CheckRows("failed");
            // Explicit current desired=false already persisted by the peer:
            // accepted no-op, never an unrelated bundle rewrite.
            Press(currentWindow, hideAll!, "actual independent OFF same-desired no-op after revisit");
            WaitFor(() => hideAll!.IsChecked == false && !vm.Settings.HideAllSettledTools &&
                observer.ReadSetting(hideAllKey) == "false" && VisibleSteps().SequenceEqual(["failed"]),
                "explicit OFF reconciles stale local editor with already-persisted peer OFF");
            Require(writes == 1 && observer.ReadSetting(successKey) == "true" &&
                observer.ReadSetting(peerKey) == "false" && HistoryIntact(),
                "same-desired OFF does not rewrite prior settings bundle or history");
            CheckRows("failed");
            Console.WriteLine("Native settled hide-all 1626 revisit: actual mounted A to inert B to A owner route retires old receipt; peer OFF defeats stale cached ON and fresh physical OFF is a same-desired no-op.");

            Press(currentWindow, successful, "actual existing successful-only switch OFF");
            WaitFor(() => successful.IsChecked == false &&
                observer.ReadSetting(successKey) == "false" && VisibleSteps().SequenceEqual(["passed", "failed"]),
                "original successful-only OFF restores both distinct rows");
            Require(writes == 2 && observer.ReadSetting(hideAllKey) == "false",
                "older bundle remains unchanged and excludes new independent key");
            CheckRows("passed", "failed");
            Console.WriteLine("Native settled hide-all 1626 restoration: independent OFF plus original preference OFF restores both original command rows.");

            // A later corrupt peer value is not a valid missing/default
            // preference and cannot be replaced by another physical toggle.
            observer.WriteSetting(hideAllKey, "bogus");
            var rejectionNotices = 0;
            var exactRejectedRow = (SettingRowViewModel)hideAll!.DataContext!;
            vm.Settings.RejectedHideAllSettledToolsEdit += row =>
            {
                if (ReferenceEquals(row, exactRejectedRow)) rejectionNotices++;
            };
            Press(currentWindow, hideAll!, "actual independent switch against invalid peer value");
            try
            {
                WaitFor(() => hideAll!.IsChecked == false && !hideAll.IsEffectivelyEnabled &&
                    !vm.Settings.HideAllSettledTools && VisibleSteps().SequenceEqual(["passed", "failed"]),
                    "rejected physical request is safely OFF and row reflects unavailable authority");
            }
            finally
            {
                var rejectedRow = (SettingRowViewModel)hideAll!.DataContext!;
                Console.WriteLine($"Native settled hide-all 1626 malformed diagnostic: checked={hideAll.IsChecked}; enabled={hideAll.IsEffectivelyEnabled}; row-enabled={rejectedRow.IsEnabled}; row-can-change={rejectedRow.CanChangeToggle}; committed={vm.Settings.HideAllSettledTools}; raw={observer.ReadSetting(hideAllKey)}; rejection-notices={rejectionNotices}; steps=[{string.Join(",", VisibleSteps())}]; current-window={ReferenceEquals(TopLevel.GetTopLevel(hideAll), currentWindow)}; actual-row-count={currentWindow.GetVisualDescendants().OfType<ToggleSwitch>().Count(toggle => ReferenceEquals(toggle.DataContext, rejectedRow))}");
            }
            Require(rejectionNotices == 1 && observer.ReadSetting(hideAllKey) == "bogus" && writes == 2 &&
                observer.ReadSetting(successKey) == "false" && HistoryIntact(),
                "invalid peer raw value and old preference survive rejected physical action");
            CheckRows("passed", "failed");
            Console.WriteLine("Native settled hide-all 1626 rejection: actual physical toggle against malformed peer value cannot hide or rewrite history, raw preference or older bundle.");

        }
        finally
        {
            settingsWindow?.Close();
            window.Close();
            vm.CloseOrchestration();
        }

        string[] VisibleSteps() => timeline.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.Bounds.Height > 0 &&
                button.Classes.Contains("workStep") && button.DataContext is TurnActivityViewModel)
            .OrderBy(button => button.TranslatePoint(default, timeline)?.Y ?? double.MaxValue)
            .Select(button => ((TurnActivityViewModel)button.DataContext!).Item.Id).ToArray();

        string[] Bodies() => timeline.GetVisualDescendants().OfType<MarkdownBody>()
            .Where(body => body.IsEffectivelyVisible && body.Bounds.Height > 0 && ReferenceEquals(body.Turn, turn))
            .OrderBy(body => body.TranslatePoint(default, timeline)?.Y ?? double.MaxValue)
            .Select(body => body.SourceText).ToArray();

        void CheckRows(params string[] ids)
        {
            Require(VisibleSteps().SequenceEqual(ids) && turn.ShowWorkDetails && turn.IsWorkExpanded &&
                turn.PresentedWorkRows.OfType<TurnActivityGroupViewModel>().Single().Entries
                    .Select(row => row.Item.Id).SequenceEqual(ids) &&
                turn.PresentedWorkRows.OfType<TurnProgressViewModel>().Single().Message == step &&
                Bodies().SequenceEqual([step.Markdown, final]) &&
                timeline.GetVisualDescendants().OfType<FindTextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.Bounds.Height > 0 && text.ChatPlainText == prompt) &&
                turn.VisibleActivities.SequenceEqual(originalRows) && HistoryIntact(),
                "actual ordinary folded work contains exact visible rows and unchanged raw progress, final, source identities");
        }

        bool HistoryIntact()
        {
            var saved = observer.GetThread(thread.ThreadId)?.Turns.SingleOrDefault();
            return RegisteredLocalOwner() && saved is not null && saved.TurnId == stored.TurnId && saved.UserMessage == prompt &&
                saved.AssistantMarkdown == final && saved.Activities.SequenceEqual([passed, failed]) &&
                saved.WorkLog is { ProgressMessages.Count: 1, FinalMarkdown: final } work &&
                work.ProgressMessages.Single() == step && observer.ReadComposerQueue().Count == 0 &&
                observer.ReadSetting("providers.configured") == "[]" &&
                observer.ReadSetting("providers.enableUpdateChecks") == "false";
        }

        bool RegisteredLocalOwner() => observer.ReadProjectLocations().Count == 1 &&
            observer.ReadProjectLocations().GetValueOrDefault(projectId) == location &&
            observer.ReadSetting(ProjectConfiguration.SettingKey(projectId)) == localConfig &&
            observer.GetThread(thread.ThreadId) is { } owner && owner.ProjectId == projectId &&
            owner.DeviceLabel == Environment.MachineName && owner.ImportedConversation is null &&
            !Directory.Exists(location) && !File.Exists(location);

        static void Press(Window owner, Button button, string description)
        {
            owner.Activate();
            Pump(120);
            button.BringIntoView();
            Pump(150);
            WaitFor(() => button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), owner) is { } point &&
                owner.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                description + " owns the actual pointer hit");
            Click(owner, button, 300);
        }
    }
}
