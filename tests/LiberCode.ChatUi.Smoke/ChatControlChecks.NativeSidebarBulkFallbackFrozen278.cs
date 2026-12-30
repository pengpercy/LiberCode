using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen Sidebar.logic.test.ts:278. The native stored activity ordering
    // is a fixture witness, not a claim about upstream created_at storage.
    // Only this new disposable synthetic SQLite database is ever deleted from.
    internal static void NativeSidebarBulkFallbackFrozen278()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "frozen-sidebar-bulk-fallback-278";
        const string survivorDraft = "Keep the exact remaining conversation draft";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(db);
        store.WriteSettings([("project.location:" + project, checkout.FullName),
            ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
        store.WriteSetting(ProjectConfiguration.SettingKey(project), new ProjectConfiguration { Pinned = true }.Serialize());
        var active = store.CreateThread(project, "Local", "thread-active", Selection);
        var survivor = store.CreateThread(project, "Local", "thread-next", Selection);
        var newest = store.CreateThread(project, "Local", "thread-newest", Selection);
        var atActive = DateTimeOffset.Parse("2026-03-09T10:05:00.000Z", CultureInfo.InvariantCulture);
        var atNext = DateTimeOffset.Parse("2026-03-09T10:07:00.000Z", CultureInfo.InvariantCulture);
        var atNewest = DateTimeOffset.Parse("2026-03-09T10:10:00.000Z", CultureInfo.InvariantCulture);
        Stamp(active, atActive); Stamp(survivor, atNext); Stamp(newest, atNewest);
        store.WriteComposerDraft(active.ThreadId, "Disposable active draft");
        store.WriteComposerDraft(newest.ThreadId, "Disposable newest draft");
        store.WriteComposerDraft(survivor.ThreadId, survivorDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        var saved = observer.GetThread(survivor.ThreadId) ?? throw new InvalidOperationException("Missing synthetic survivor.");
        var savedJson = Exact(saved);
        var original = observer.ListThreads().Select(Exact).ToArray();
        Require(observer.GetThread(active.ThreadId)?.LastActivityAt == atActive &&
            observer.GetThread(newest.ThreadId)?.LastActivityAt == atNewest && saved.LastActivityAt == atNext &&
            original.Length == 3 && observer.ListThreads().All(thread => thread.Turns.Count == 0 &&
                thread.ProjectId == project && !thread.IsPinned && !thread.IsSettled),
            "three exact ordinary local disposable records have the frozen relative timestamps in existing native activity slots");
        var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, IsTerminalOpen = false,
            IsRightPanelOpen = false, ActiveThread = store.GetThread(active.ThreadId) };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1220, Height = 820, DataContext = vm };
        try
        {
            window.Show(); window.Activate(); Pump(180);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var overlay = window.FindControl<Grid>("DeleteConversationOverlay")!;
            var title = window.FindControl<TextBlock>("DeleteConversationTitle")!;
            var cancel = window.FindControl<Button>("CancelConversationDeletionButton")!;
            var accept = overlay.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("destructive"));
            WaitFor(() => window.IsActive && Row(active.ThreadId) is not null && Row(survivor.ThreadId) is not null &&
                Row(newest.ThreadId) is not null && vm.ActiveThread?.ThreadId == active.ThreadId && Original(),
                "actual exact old active and both independently durable local recent rows are mounted");
            var visualOrder = new[] { newest.ThreadId, survivor.ThreadId, active.ThreadId };
            Require(vm.VisibleRecentThreads.Select(row => row.Thread.ThreadId).SequenceEqual(visualOrder) &&
                visualOrder.Select(id => Row(id)!.TranslatePoint(default, window)?.Y).ToArray() is [double top, double middle, double bottom] &&
                top < middle && middle < bottom,
                "the actual mounted newest and next rows are physically above the selected oldest active row");
            var newestRow = Row(newest.ThreadId)!;
            var point = OwnedPoint(newestRow);
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left, mod); window.MouseUp(point, MouseButton.Left, mod);
            WaitFor(() => vm.ActiveThread?.ThreadId == active.ThreadId && SelectedPair() && Original(),
                "actual modifier selection marks exactly active plus newest without navigating or deleting");
            var action = OpenDelete(Row(newest.ThreadId)!);
            ClickMenu(action);
            WaitFor(() => overlay.IsEffectivelyVisible && cancel.IsFocused &&
                title.Text is "删除 2 个会话？" or "Delete 2 conversations?", "actual native bulk confirmation owns the exact accepted pair");
            Require(SelectedPair() && Original(), "the pending exact bulk confirmation has no durable effect");
            Console.WriteLine("Native sidebar frozen bulk fallback preflight: exact oldest active and newest rows selected physically, middle survivor mounted; confirmation leaves synthetic records untouched.");
            var activations = new List<string>();
            void TrackActive(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(MainWindowViewModel.ActiveThread) && vm.ActiveThread is { } current)
                    activations.Add(current.ThreadId);
            }
            vm.PropertyChanged += TrackActive;
            try
            {
                ClickOwned(accept);
                WaitFor(() => !overlay.IsEffectivelyVisible && observer.GetThread(active.ThreadId) is null &&
                    observer.GetThread(newest.ThreadId) is null && vm.ActiveThread?.ThreadId == survivor.ThreadId &&
                    vm.ComposerText == survivorDraft && Row(survivor.ThreadId) is not null,
                    "physical confirmation deletes exact synthetic pair and routes only to remaining same-project conversation");
            }
            finally { vm.PropertyChanged -= TrackActive; }
            Require(activations.Count > 0 && activations.All(id => id == survivor.ThreadId) &&
                observer.ListThreads().Select(thread => thread.ThreadId).SequenceEqual([survivor.ThreadId]) &&
                vm.Threads.Select(thread => thread.ThreadId).SequenceEqual([survivor.ThreadId]) &&
                observer.GetThread(survivor.ThreadId) is { } remaining && Exact(remaining) == savedJson &&
                observer.ReadComposerDraft(survivor.ThreadId) == survivorDraft &&
                observer.ReadComposerDraft(active.ThreadId) is null && observer.ReadComposerDraft(newest.ThreadId) is null &&
                !vm.IsBatchSelection && observer.ReadComposerQueue().Count == 0 && !checkout.EnumerateFileSystemInfos().Any(),
                "the removed newest never becomes an intermediate destination; sole survivor and draft remain exact, only synthetic pair deleted");
            Console.WriteLine("Native sidebar frozen bulk fallback accepted: physical exact pair deletion skips newest and selects sole middle survivor with untouched record and draft.");

            Button? Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id && button.Bounds.Width > 0 && button.Bounds.Height > 0);
            bool SelectedPair() => vm.SelectedThreads.Select(thread => thread.ThreadId).ToHashSet(StringComparer.Ordinal)
                .SetEquals([active.ThreadId, newest.ThreadId]);
            bool Original() => observer.ListThreads().Select(Exact).SequenceEqual(original) &&
                observer.ReadComposerDraft(active.ThreadId) == "Disposable active draft" &&
                observer.ReadComposerDraft(newest.ThreadId) == "Disposable newest draft" &&
                observer.ReadComposerDraft(survivor.ThreadId) == survivorDraft && observer.ReadComposerQueue().Count == 0;
            Point OwnedPoint(Control control)
            {
                Point? target = null;
                WaitFor(() =>
                {
                    if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled) return false;
                    foreach (var fraction in new[] { .5, .7, .3 })
                        if (control.TranslatePoint(new Point(control.Bounds.Width * fraction, control.Bounds.Height / 2), window) is { } candidate &&
                            window.InputHitTest(candidate) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)))
                        { target = candidate; return true; }
                    return false;
                }, "actual native row or modal button owns physical hit point");
                return target!.Value;
            }
            void ClickOwned(Button button)
            {
                var at = OwnedPoint(button);
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(130);
            }
            MenuItem OpenDelete(Button row)
            {
                var at = OwnedPoint(row);
                window.MouseMove(at); window.MouseDown(at, MouseButton.Right); window.MouseUp(at, MouseButton.Right);
                MenuItem? delete = null;
                WaitFor(() => (delete = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                    .SingleOrDefault(menu => menu.IsOpen)?.Items.OfType<MenuItem>().SingleOrDefault(item => item.Header is "删除" or "Delete"))
                    is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds.Height: > 0 }, "actual native context menu deletion action mounted");
                return delete!;
            }
            void ClickMenu(MenuItem item)
            {
                var popup = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("No actual delete menu popup.");
                var at = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)
                    ?? throw new InvalidOperationException("No actual delete menu hit point.");
                Require(popup.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, item) || item.IsVisualAncestorOf(hit)),
                    "actual menu deletion action owns its physical activation point");
                popup.MouseMove(at); popup.MouseDown(at, MouseButton.Left); popup.MouseUp(at, MouseButton.Left); Pump(120);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        static string Exact(ThreadRecord thread) => JsonSerializer.Serialize(thread, LiberCodeJsonContext.Default.ThreadRecord);
        void Stamp(ThreadRecord record, DateTimeOffset instant)
        {
            // Existing native DB has updated_at and LastActivityAt, not T3's
            // created_at model. Seed only the private synthetic fixture slots.
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "UPDATE threads SET updated_at=$stamp, payload_json=$payload WHERE thread_id=$id";
            command.Parameters.AddWithValue("$stamp", instant.ToString("O", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$payload", Exact(record with { LastActivityAt = instant }));
            command.Parameters.AddWithValue("$id", record.ThreadId);
            Require(command.ExecuteNonQuery() == 1, "only exact synthetic timestamp row is initialized");
        }
    }
}
