using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeHiddenRouteReveal()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "hidden-route-reveal";
        var home = Directory.CreateTempSubdirectory("lc-hidden-reveal-");
        try
        {
            var database = Path.Combine(home.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, home.CreateSubdirectory("checkout").FullName);
            var owner = store.CreateThread(project, "Fixture", "Near source", Selection);
            var rows = new List<string> { owner.ThreadId };
            for (var i = 0; i < 28; i++)
                rows.Add(store.CreateThread(project, "Fixture", $"Intervening row {i}", Selection).ThreadId);
            var distant = store.CreateThread(project, "Fixture", "Exact distant conversation", Selection);
            rows.Add(distant.ThreadId);
            store.WriteThreadUiStates(rows.Select((id, rank) => new KeyValuePair<string, ThreadUiState>(
                id, new(false, false, false, null, true, rank, null, null))).ToArray());
            store.AppendTurn(owner.ThreadId, "Open existing conversation",
                $"[Open distant conversation](t3-thread://v2/local/{distant.ThreadId})", Selection);
            store.AppendTurn(distant.ThreadId, "Return to the near conversation",
                $"[Return near](t3-thread://v2/local/{owner.ThreadId})", Selection);
            store.WriteComposerDraft(owner.ThreadId, "Near unsent draft");
            store.WriteComposerDraft(distant.ThreadId, "Distant unsent draft");
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(owner.ThreadId), IsSidebarOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1080, Height = 545, DataContext = vm };
            var launches = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launches.Add);
            window.Show();
            window.Activate();
            try
            {
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var scroll = sidebar.FindControl<ScrollViewer>("RecentThreadScroll")!;
                ScrollContentPresenter? Viewport() => scroll.GetVisualDescendants().OfType<ScrollContentPresenter>()
                    .FirstOrDefault();
                Button? Row(string id) => scroll.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
                bool Revealed(string id) => Row(id) is { IsEffectivelyVisible: true } row &&
                    Viewport() is { Bounds.Height: > 0 } viewport &&
                    row.TranslatePoint(default, viewport) is { } top && top.Y >= -0.5 &&
                    top.Y + row.Bounds.Height <= viewport.Bounds.Height + 0.5;
                TextBox Editor() => window.GetVisualDescendants().OfType<TextBox>()
                    .Single(box => box.Name == "MessageInput" && box.IsEffectivelyVisible);
                void Route(string expected, string draft)
                {
                    var link = window.GetVisualDescendants().OfType<Button>()
                        .Single(button => button.Name == "NativeThreadLink" && button.IsEffectivelyVisible && button.IsEnabled);
                    Click(window, link, settleMs: 240);
                    WaitFor(() => vm.ActiveThread?.ThreadId == expected && vm.ComposerText == draft && Editor().Text == draft,
                        "the actual transcript link routes and binds the exact selected existing draft");
                    Require(launches.Count == 0, "local thread reveal is not an external launch");
                }
                void SetSidebar(bool opened)
                {
                    vm.IsSidebarOpen = opened;
                    WaitFor(() => sidebar.IsEffectivelyVisible == opened &&
                        (!opened || Viewport()?.Bounds.Width > 0), "the actual native sidebar applies its pane visibility");
                    Pump(340);
                }
                void Top()
                {
                    scroll.Offset = default;
                    WaitFor(() => scroll.Offset.Y < .5, "the actual sidebar can be manually moved back to the beginning");
                    Pump(65);
                }
                bool DistantSelected() => Row(distant.ThreadId)?.DataContext is ThreadRow { IsSelected: true };
                bool UnchangedDrafts() =>
                    store.ReadComposerDraft(owner.ThreadId) == "Near unsent draft" &&
                    store.ReadComposerDraft(distant.ThreadId) == "Distant unsent draft" &&
                    store.GetThread(owner.ThreadId)?.Turns.Count == 1 &&
                    store.GetThread(distant.ThreadId)?.Turns.Count == 1 && store.ReadComposerQueue().Count == 0;
                WaitFor(() => vm.ComposerText == "Near unsent draft" && scroll.ScrollBarMaximum.Y > 200 &&
                    Row(distant.ThreadId) is not null && Revealed(owner.ThreadId), "native list is tall and the exact distant row is mounted");
                Top();
                Require(!Revealed(distant.ThreadId) && UnchangedDrafts(), "the initial distant row is genuinely off-viewport");

                SetSidebar(false);
                var hiddenOffset = scroll.Offset.Y;
                Require(hiddenOffset < .5 && !sidebar.IsEffectivelyVisible,
                    $"hidden fixture starts with the actual sidebar closed and at the known top offset; y={hiddenOffset:F2}");
                Route(distant.ThreadId, "Distant unsent draft");
                var input = Editor();
                Require(input.Focus(), "the actual foreground draft editor owns the native focus before reopening");
                Pump(130);
                var projected = vm.VisibleRecentThreads.SingleOrDefault(row => row.Thread.ThreadId == distant.ThreadId);
                Console.WriteLine($"W1053 hidden fixture: inputFocused={input.IsFocused}; sameEditor={ReferenceEquals(input, Editor())}; " +
                    $"sidebarVisible={sidebar.IsEffectivelyVisible}; offset={scroll.Offset.Y:F2}; " +
                    $"projectedSelected={projected?.IsSelected}; mountedRow={Row(distant.ThreadId) is not null}; " +
                    $"mountedSelected={DistantSelected()}; draftsUnchanged={UnchangedDrafts()}.");
                Require(vm.ActiveThread?.ThreadId == distant.ThreadId && projected?.IsSelected == true,
                    "the hidden sidebar's exact backing row selection follows the actual routed thread");
                Require(!sidebar.IsEffectivelyVisible && Math.Abs(scroll.Offset.Y - hiddenOffset) < .5,
                    $"the actual hidden viewport did not move during routing; before={hiddenOffset:F2}; after={scroll.Offset.Y:F2}");
                Require(input.IsFocused && ReferenceEquals(input, Editor()),
                    "the actual routed draft editor remains focused while the sidebar is closed");
                Require(UnchangedDrafts(), "hidden routing preserves both SQLite drafts and turns, with no queue writes");
                SetSidebar(true);
                WaitFor(DistantSelected, "the reopened sidebar's actual rendered row shows the same selected thread");
                Require(vm.ActiveThread?.ThreadId == distant.ThreadId && Editor() == input && input.IsFocused,
                    "showing the sidebar preserves the selected route and actual native draft focus");
                Require(UnchangedDrafts(), "showing the sidebar preserves both SQLite drafts and turns, with no queue writes");
                for (var tick = 0; tick < 24 && !Revealed(distant.ThreadId); tick++) Pump(25);
                Require(Revealed(distant.ThreadId) && scroll.Offset.Y > 100,
                    "W1053 red: the real sidebar must reveal its exact pending distant conversation once it becomes visible.");

                Top();
                SetSidebar(false);
                SetSidebar(true);
                Require(scroll.Offset.Y < .5 && !Revealed(distant.ThreadId) && input.IsFocused,
                    "manual scroll wins after the committed reveal, reopening must not replay it");

                Route(owner.ThreadId, "Near unsent draft");
                Route(distant.ThreadId, "Distant unsent draft");
                WaitFor(() => Revealed(distant.ThreadId), "the prior visible path still reveals the actual distant row");
                Route(owner.ThreadId, "Near unsent draft");
                Top();
                SetSidebar(false);
                Route(distant.ThreadId, "Distant unsent draft");
                Route(owner.ThreadId, "Near unsent draft");
                Require(Editor().Focus(), "the latest near-route draft takes focus before reopening");
                SetSidebar(true);
                Require(vm.ActiveThread?.ThreadId == owner.ThreadId && Revealed(owner.ThreadId) &&
                    !Revealed(distant.ThreadId) && scroll.Offset.Y < .5 && Editor().IsFocused && UnchangedDrafts(),
                    "reopening ignores the superseded hidden route and does not touch drafts or messages");
                Console.WriteLine("Native hidden route reveal: exact distant selection on first open, no replay or stale reveal, drafts and focus unchanged.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { home.Delete(recursive: true); }
    }
}
