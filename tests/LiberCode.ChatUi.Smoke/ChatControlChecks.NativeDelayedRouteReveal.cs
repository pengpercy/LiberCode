using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDelayedRouteReveal()
    {
        // Frozen routeReveal.browser.test.tsx:70. A real notification of later tag
        // membership projects 5 -> 50 rows without a second navigation request.
        const string tag = "Ready";
        const string setting = "workspace.sidebar.thread-tag";
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var root = Directory.CreateTempSubdirectory("delayed-route-");
        try
        {
            var db = Path.Combine(root.FullName, "sidebar.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:fixture", root.FullName);
            var threads = Enumerable.Range(0, 50).Select(i =>
                store.CreateThread("fixture", "Fixture", $"Thread {i}", Selection)).ToArray();
            store.WriteThreadUiStates(threads.Select((thread, index) => new KeyValuePair<string, ThreadUiState>(
                thread.ThreadId, new(false, false, false, null, true, index, null, null))).ToArray());
            var target = threads[40];
            store.WriteComposerDraft(target.ThreadId, "Untouched draft");
            store.WriteSetting(setting, tag);
            foreach (var thread in threads.Take(5)) store.SetThreadTag(thread.ThreadId, tag, true);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var window = new Window { Width = 450, Height = 510, Content = sidebar };
            window.Show();
            try
            {
                Pump(250);
                Button[] Rows() => sidebar.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.Classes.Contains("threadRow") && button.IsEffectivelyVisible && button.DataContext is ThreadRow).ToArray();
                var scroll = Rows().First().FindAncestorOfType<ScrollViewer>()!;
                var viewport = Rows().First().FindAncestorOfType<ScrollContentPresenter>()!;
                Button? Target() => Rows().SingleOrDefault(row => ((ThreadRow)row.DataContext!).Thread.ThreadId == target.ThreadId);
                Require(Rows().Length == 5 && Target() is null && vm.ActiveThread?.ThreadId == threads[0].ThreadId,
                    "only the first five rows are projected");
                vm.SelectThreadCommand.Execute(target);
                Pump(250);
                Require(vm.ActiveThread?.ThreadId == target.ThreadId && vm.ComposerText == "Untouched draft" &&
                    Target() is null && Rows().Length == 5 && vm.SidebarTagFilter == tag,
                    "the destination opens without widening the filter before its row arrives");

                void PublishTarget(bool include) => typeof(MainWindowViewModel).GetMethod("SetThreadTag", hidden)!
                    .Invoke(vm, [target.ThreadId, tag, include]);
                foreach (var thread in threads.Skip(5).Where(t => t.ThreadId != target.ThreadId))
                    store.SetThreadTag(thread.ThreadId, tag, true);
                PublishTarget(true);
                Pump(320);
                Require(Rows().Length == 50 && vm.RecentThreads[40].Thread.ThreadId == target.ThreadId &&
                    Target()?.DataContext is ThreadRow { IsSelected: true }, "the late active row is physically mounted at index 40");
                bool Revealed() => Target() is { } row && row.TranslatePoint(default, viewport) is { } point &&
                    point.Y >= -0.5 && point.Y + row.Bounds.Height <= viewport.Bounds.Height + .5;
                for (var i = 0; i < 20 && !Revealed(); i++) Pump(20);
                Require(Revealed() && scroll.Offset.Y > 100, "a late sidebar row is revealed without navigating a second time");
                scroll.Offset = default;
                Pump(100);
                PublishTarget(false);
                Pump(120);
                PublishTarget(true);
                Pump(220);
                Require(Target() is not null && !Revealed() && scroll.Offset.Y < .5,
                    "after the reveal is consumed a later projection cannot steal the user's scroll position");

                PublishTarget(false);
                vm.SelectThreadCommand.Execute(threads[0]);
                Pump(130);
                vm.SelectThreadCommand.Execute(target);
                Pump(160);
                vm.ActiveThread = threads[0];
                vm.ActiveThread = target;
                PublishTarget(true);
                Pump(220);
                Require(Target() is not null && !Revealed() && scroll.Offset.Y < .5,
                    "an old route cannot reveal a late row after an A-B-A visit");
                using var witness = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                Require(witness.ReadSetting(setting) == tag && witness.ReadComposerDraft(target.ThreadId) == "Untouched draft" &&
                    witness.GetThread(target.ThreadId)!.Turns.Count == 0 && witness.ReadComposerQueue().Count == 0,
                    "late reveal does not change filters, send, enqueue, or rewrite the draft");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
        Console.WriteLine("Native delayed route: 5 -> 50, row 40 revealed once; remount and expired A-B-A route stayed put.");
    }
}
