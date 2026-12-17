using System.Reflection;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkLogShellLookup(bool dark)
    {
        const string raw = "command -v git";
        var vm = new ChatTurnViewModel(new("lookup-turn", "Run", "", "Codex", "Fixture", "", Time, [], [],
            Execution: new(Selection, null, null, Status: ThreadStatus.Running))) { IsLive = true };
        var set = typeof(ChatTurnViewModel).GetMethod("SetLiveActivities", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Set(raw);
        var log = new TurnWorkLogView { DataContext = vm };
        var window = new Window { Width = 800, Height = 690, Content = log,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        window.Show();
        try
        {
            Pump(240);
            if (!vm.ShowWorkDetails && log.FindControl<Button>("TurnWorkHeader") is { IsEffectivelyVisible: true } heading)
            {
                Click(window, heading);
                Pump(260);
            }
            var group = log.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                b.IsEffectivelyVisible && b.Classes.Contains("workGroupHeader"));
            if (group?.DataContext is TurnActivityGroupViewModel { IsExpanded: false })
            {
                Click(window, group);
                Pump(200);
            }
            var step = log.GetVisualDescendants().OfType<Button>().Single(b =>
                b.IsEffectivelyVisible && b.Classes.Contains("workStep"));
            Require(step.DataContext is TurnActivityViewModel activity &&
                activity.Item.Title == raw && activity.IsCommand,
                "a real mounted running command row retains the original probe text");
            Console.WriteLine("W1085 native preflight: the exact running lookup row is mounted.");
            Console.WriteLine("W1085 native program labels: " + string.Join(",", VisiblePrograms().Select(t => t.Text)));
            Require(!VisiblePrograms().Any(),
                "W1085 red: a mounted shell lookup must not identify an executed program.");
            Set("command git status");
            Pump(240);
            Require(VisiblePrograms().Any(t => t.Text == "git"),
                "the same mounted row identifies a direct execution instead of treating it as a probe");
            Console.WriteLine("Native work log shell lookup: probe unnamed, direct execution named, original trace intact.");
        }
        finally { window.Close(); }

        void Set(string text) => set.Invoke(vm, [new TurnActivityItem[]
            { new("lookup-item", ActivityKind.Command, text, "", Time, Lifecycle: TurnActivityLifecycle.Running) }]);
        IEnumerable<TextBlock> VisiblePrograms() => log.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Name is "RunningActivityProgram" or "RunningGroupProgram");
    }
}
