using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeSidebarInPlaceReveal()
    {
        var engine = new InMemoryOrchestrationEngine();
        var first = engine.CreateThread("sidebar-reveal-fixture", "Fixture", "Initial fixture row", Selection);
        for (var i = 0; i < 50; i++)
            engine.CreateThread(first.ProjectId, "Fixture", $"Passive fixture row {i}", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = first };
        var sidebar = new WorkspaceSidebar { DataContext = workspace };
        var window = new Window { Width = 450, Height = 480, Content = sidebar };
        window.Show();
        try
        {
            Pump(250);
            var scroll = Rows().First().FindAncestorOfType<ScrollViewer>()!;
            Require(scroll.ScrollBarMaximum.Y > 145, "the actual fixture list can scroll away from its origin");
            scroll.Offset = new Vector(0, 125);
            Pump(110);
            var before = scroll.Offset.Y;
            Require(before > 100, "the sidebar begins at a nonzero transient scroll position");

            var selected = Rows().First(row => row.DataContext is ThreadRow data &&
                data.Thread.ThreadId != first.ThreadId && row.TranslatePoint(default, scroll) is { Y: > 20 } p &&
                p.Y + row.Bounds.Height < scroll.Viewport.Height - 20);
            var id = ((ThreadRow)selected.DataContext!).Thread.ThreadId;
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var routeEvent = typeof(MainWindowViewModel).GetEvent("SidebarRouteRevealRequested", hidden)!;
            var pending = typeof(WorkspaceSidebar).GetField("_waitingForRouteRow", hidden)!;
            var routeRequests = new List<string>();
            Action<string> onRoute = routeRequests.Add;
            routeEvent.GetAddMethod(nonPublic: true)!.Invoke(workspace, [onRoute]);
            var offsetChanges = 0;
            scroll.PropertyChanged += (_, args) =>
            {
                if (args.Property == ScrollViewer.OffsetProperty) offsetChanges++;
            };
            var exactOffset = scroll.Offset;
            Require(pending.GetValue(sidebar) is null && routeRequests.Count == 0,
                "initial fully arranged visible row has no pending route reveal");
            Click(window, selected, settleMs: 295);
            Require(workspace.ActiveThread?.ThreadId == id &&
                    engine.GetThread(id)!.Turns.Count == 0,
                "opening an already visible canned row changes selection without sending");
            Near(scroll.Offset.Y, before, "opening the visible row retains the sidebar scroll position");
            Require(scroll.Offset == exactOffset && offsetChanges == 0 &&
                routeRequests.Count == 0 && pending.GetValue(sidebar) is null,
                "frozen sidebar in-place click neither requests route reveal nor changes the actual offset, with no pending receipt");
            Console.WriteLine("Native sidebar in-place frozen :52 vector: physical fully visible row clicks in place; exact offset unchanged, no offset notifications, no route reveal or pending receipt.");
            var viewport = Rows().First().FindAncestorOfType<ScrollContentPresenter>()!;
            var target = workspace.RecentThreads[40].Thread;
            Button? TargetRow() => Rows().SingleOrDefault(row => ((ThreadRow)row.DataContext!).Thread.ThreadId == target.ThreadId);
            Require(TargetRow() is { } initial && initial.TranslatePoint(default, viewport) is { } oldTop && oldTop.Y >= viewport.Bounds.Height,
                "the route target starts below the actual sidebar viewport");

            var clickedThread = workspace.ActiveThread!;
            workspace.SelectThreadCommand.Execute(target);
            workspace.ActiveThread = clickedThread;
            workspace.ActiveThread = target;
            Pump(160);
            Near(scroll.Offset.Y, before, "an old route reveal cannot scroll on an A-B-A revisit");

            workspace.ActiveThread = clickedThread;
            Pump(80);
            routeRequests.Clear();
            offsetChanges = 0;
            workspace.SelectThreadCommand.Execute(target);
            bool Revealed() => workspace.ActiveThread?.ThreadId == target.ThreadId &&
                TargetRow() is { } rendered && rendered.TranslatePoint(default, viewport) is { } top && top.Y >= -0.5 &&
                top.Y + rendered.Bounds.Height <= viewport.Bounds.Height + 0.5;
            for (var tick = 0; tick < 20 && !Revealed(); tick++) Pump(20);
            Require(Revealed(), "programmatically opening a distant conversation reveals its actual sidebar row");
            Require(scroll.Offset.Y > before && engine.GetThread(target.ThreadId)!.Turns.Count == 0,
                "the distant route moves only the real sidebar viewport without sending");
            Require(routeRequests.SequenceEqual([target.ThreadId]) && offsetChanges > 0 &&
                scroll.Offset != exactOffset && pending.GetValue(sidebar) is null,
                "the same observers detect the exact positive programmatic route and real scroll; receipt consumed once");
            routeEvent.GetRemoveMethod(nonPublic: true)!.Invoke(workspace, [onRoute]);
            Console.WriteLine("Native sidebar in-place reveal accepted: exact no-request/no-scroll visible click, positive offscreen observer and consumed receipt, stale ABA remains inert.");
        }
        finally { window.Close(); }

        IEnumerable<Button> Rows() => sidebar.GetVisualDescendants().OfType<Button>().Where(button =>
            button.Classes.Contains("threadRow") && button.IsEffectivelyVisible && button.DataContext is ThreadRow);
    }
}
