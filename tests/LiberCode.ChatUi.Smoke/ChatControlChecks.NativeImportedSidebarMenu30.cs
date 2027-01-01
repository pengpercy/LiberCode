using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen threadActionMenu.logic.test.ts:30. Only observe actual mounted
    // imported-preview native menu affordances. Never invoke a mutating item,
    // fabricate a remote scope, restore an actual user snapshot, or write a DB.
    internal static void NativeImportedSidebarMenu30()
    {
        var seed = new InMemoryOrchestrationEngine();
        var first = Make("ordinary forward", false);
        var second = Make("ordinary reversed", true);
        var snapshot = new PreviewConversationSnapshot(1, first.ThreadId, [first, second], []);
        var observations = new List<(string Label, bool Enabled)>();
        // The same explicitly interactive static demo presentation is a
        // comparator only; no real desktop/provider is started or invoked.
        Inspect(imported: false);
        Inspect(imported: true);
        Console.WriteLine("Native imported sidebar menu 30 preflight: real imported MainWindow sidebar and exact forward/reversed persisted-snapshot rows, measured physical context menu opens, ordinary writable-demo and Copy affordances retained, no action invoked.");
        if (observations.Any(item => item.Enabled))
            Console.WriteLine("Native imported sidebar menu 30 old outcome: actual read-only imported snapshot still exposes enabled native mutating lifecycle menu items.");
        Require(observations.Count >= 14 && observations.All(item => !item.Enabled),
            "Native imported sidebar menu 30 regression: read-only imported native lifecycle menu actions must be disabled in either direction");
        Console.WriteLine("Native imported sidebar menu 30 accepted: actual read-only forward/reversed native lifecycle menu items disabled, available snooze children disabled, Copy and writable-demo controls retained, source unchanged.");

        ThreadRecord Make(string title, bool reversed)
        {
            var owner = seed.CreateThread("fixture-sidebar-menu30", "Fixture", title, Selection);
            seed.AppendTurn(owner.ThreadId, "Inert user", "Inert completed reply", Selection,
                execution: new(Selection, null, null, Status: ThreadStatus.Completed, ApplicationRunId: "run-" + owner.ThreadId));
            return seed.GetThread(owner.ThreadId)! with { IsPinned = reversed, IsSettled = reversed };
        }

        void Inspect(bool imported)
        {
            var engine = new InMemoryOrchestrationEngine([first, second]);
            var original = engine.ListThreads().ToDictionary(thread => thread.ThreadId);
            string? initialActiveId = null;
            var vm = imported
                ? new MainWindowViewModel(engine, true, snapshot)
                : new MainWindowViewModel(engine, staticPreview: true);
            vm.Settings.StopProviderBackgroundRefresh();
            var window = new MainWindow { DataContext = vm, Width = 1200, Height = 820 };
            try
            {
                window.Show();
                window.Activate();
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                WaitFor(() => vm.IsSidebarOpen && sidebar.IsEffectivelyVisible && sidebar.Bounds.Width > 0 &&
                    sidebar.IsAttachedToVisualTree(), "actual MainWindow sidebar is visible without any synthetic layout override");
                Require(vm.IsStaticPreview && vm.IsImportedPreview == imported &&
                    vm.CanWriteMainConversation == !imported && vm.IsSettledSectionOpen &&
                    vm.Threads.Count == original.Count,
                    "actual imported snapshot is read-only; native settled disclosure is already open; demo comparator remains writable");
                initialActiveId = vm.ActiveThread?.ThreadId;
                foreach (var source in new[] { first, second })
                {
                    var reversed = source.ThreadId == second.ThreadId;
                    Button? anchor = null;
                    WaitFor(() => (anchor = sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.Classes.Contains("threadRow") && button.IsEffectivelyVisible &&
                        button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                        button.DataContext is ThreadRow row && row.Thread.ThreadId == source.ThreadId)) is not null,
                        "actual original source row is reachable in actual MainWindow sidebar");
                    Require(anchor!.DataContext is ThreadRow row && row.Thread.IsPinned == reversed &&
                        row.Thread.IsSettled == reversed && row.Thread.Status == ThreadStatus.Completed &&
                        row.Thread.Title == source.Title && row.Thread.Turns.SequenceEqual(source.Turns),
                        "actual original forward/reversed lifecycle flags and completed source are retained");
                    anchor.BringIntoView();
                    Pump(100);
                    Point? at = null;
                    WaitFor(() =>
                    {
                        foreach (var y in new[] { .5, .25, .75 })
                        foreach (var x in new[] { .5, .25, .75 })
                            if (anchor.TranslatePoint(new Point(anchor.Bounds.Width * x, anchor.Bounds.Height * y), window) is { } point &&
                                OwnsHit(point)) { at = point; return true; }
                        return false;
                    }, "actual sidebar row owns a measured physical context pointer");
                    var location = at!.Value;
                    window.MouseMove(location);
                    Require(OwnsHit(location), "same actual row owns pointer after movement");
                    window.MouseDown(location, MouseButton.Right);
                    window.MouseUp(location, MouseButton.Right);
                    ContextMenu? menu = null;
                    WaitFor(() => (menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                        .SingleOrDefault(candidate => candidate.IsOpen)) is not null,
                        "real right click opens the actual native source context menu");
                    try
                    {
                        // Native local actions which exist in both lifecycle
                        // directions. Missing snoozed state is not invented in
                        // an imported snapshot; available children are checked.
                        var required = new[]
                        {
                            reversed ? ("取消置顶", "Unpin") : ("置顶", "Pin"),
                            reversed ? ("撤销收尾", "Un-settle") : ("收尾", "Settle"),
                            ("重命名", "Rename conversation"), ("重新生成标题", "Regenerate title"),
                            ("自动收尾", "Auto-settle"), ("归档", "Archive"), ("删除", "Delete")
                        };
                        var items = required.Select(label => Find(menu!, label.Item1, label.Item2, required: true)!).ToArray();
                        var snooze = Find(menu!, "暂缓", "Snooze", required: false);
                        var wake = Find(menu!, "唤醒会话", "Wake conversation", required: false);
                        if (imported)
                        {
                            observations.AddRange(items.Select(item => (item.Header?.ToString() ?? "", item.IsEnabled)));
                            foreach (var optional in new[] { snooze, wake }.OfType<MenuItem>())
                            {
                                observations.Add((optional.Header?.ToString() ?? "", optional.IsEnabled));
                                observations.AddRange(optional.Items.OfType<MenuItem>().Select(child =>
                                    (child.Header?.ToString() ?? "", child.IsEnabled)));
                            }
                        }
                        else
                        {
                            // The demo has no durable auto-settle writer;
                            // don't assert that unsupported action is enabled.
                            Require(items.Take(4).Concat(items.Skip(5)).All(item => item.IsEnabled),
                                "writable demo native forward/reverse core menu items remain enabled");
                        }
                        var copy = Find(menu!, "复制", "Copy", required: true)!;
                        Require(copy.IsEnabled && Find(copy, "会话 ID", "Conversation ID", required: true) is { IsEnabled: true },
                            "independent read-only Copy remains available; no clipboard write needed");
                        Require(Unchanged(), "right-click observation never mutates the source or selection");
                        Console.WriteLine($"Native imported sidebar menu 30 diagnostic: imported={imported}, reversed={reversed}, actual items={string.Join("|", items.Select(item => $"{item.Header}:{item.IsEnabled}"))}, snooze={snooze?.IsEnabled}, wake={wake?.IsEnabled}, copy={copy.IsEnabled}.");
                    }
                    finally { menu!.Close(); Pump(60); }
                    Require(Unchanged(), "closing native context menu leaves the exact original snapshot unchanged");

                    bool OwnsHit(Point point) => window.InputHitTest(point) is Visual hit &&
                        (ReferenceEquals(hit, anchor) || anchor.IsVisualAncestorOf(hit));
                }
            }
            finally { window.Close(); vm.CloseOrchestration(); Pump(30); }

            bool Unchanged() => engine.ListThreads().Count == original.Count &&
                engine.ListThreads().All(thread => original.TryGetValue(thread.ThreadId, out var before) && thread == before) &&
                vm.Threads.Count == original.Count &&
                vm.Threads.All(thread => original.TryGetValue(thread.ThreadId, out var before) && thread == before) &&
                engine.ListThreads().All(thread => engine.GetEvents(thread.ThreadId).Count == 0) &&
                vm.ActiveThread?.ThreadId == initialActiveId;
        }

        static MenuItem? Find(ItemsControl parent, string zh, string en, bool required)
        {
            var item = parent.Items.OfType<MenuItem>().SingleOrDefault(candidate =>
                candidate.Header is string label && (label == zh || label == en));
            if (required) Require(item is not null, "actual native menu item exists: " + en);
            return item;
        }
    }
}
