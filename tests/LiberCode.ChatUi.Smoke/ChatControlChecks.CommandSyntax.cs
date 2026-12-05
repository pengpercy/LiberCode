using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task CommandSyntaxColors()
    {
        const string command = "printf --format '%s' $NAME | grep -n 12 # comment\nprintf second-line";
        var item = new TurnActivityItem("command-fixture", ActivityKind.Command, command, "", Time,
            CommandOutput: "terminal output stays untouched", Lifecycle: TurnActivityLifecycle.Completed);
        var vm = new ChatTurnViewModel(new ChatTurnRecord("command-turn", "Request", "Answer",
            "Fixture", "Offline", "", Time, [item], [], Execution: new(Selection, null, null), WorkLog: MakeWork(0)));
        var work = new TurnWorkLogView { DataContext = vm };
        var window = new Window { Width = 800, Height = 690, Content = new StackPanel { Children = { work } },
            RequestedThemeVariant = ThemeVariant.Dark };
        window.Show();
        try
        {
            Pump(170);
            if (!vm.ShowWorkDetails) Click(window, work.FindControl<Button>("TurnWorkHeader")!);
            Pump(260);
            var group = work.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.IsEffectivelyVisible && b.Classes.Contains("workGroupHeader"));
            if (group?.DataContext is TurnActivityGroupViewModel { IsExpanded: false })
            {
                Click(window, group);
                Pump(200);
            }
            Require(!work.GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                    block.IsEffectivelyVisible && ShellCommandAppearance.GetSource(block) is not null),
                "a collapsed tool step does not display the command syntax block");
            var step = work.GetVisualDescendants().OfType<Button>()
                .Single(b => b.IsEffectivelyVisible && b.Classes.Contains("workStep"));
            Require(step.Bounds.Height <= 30,
                "the individual collapsed step exposes a single-line preview");
            Click(window, step);
            Pump(210);
            var commandBlock = work.GetVisualDescendants().OfType<FindTextBlock>()
                .Single(block => block.IsEffectivelyVisible && ShellCommandAppearance.GetSource(block) == command);
            var runs = commandBlock.Inlines!.OfType<Run>().ToArray();
            Require((runs[0].Foreground as ISolidColorBrush)?.Color == Color.Parse("#d2a8ff") &&
                runs.Any(run => run.Text == "'%s'" && run.Foreground is ISolidColorBrush stringBrush &&
                    stringBrush.Color == Color.Parse("#a5d6ff")) &&
                runs.Any(run => run.Text == "$NAME" && run.Foreground is ISolidColorBrush variableBrush &&
                    variableBrush.Color == Color.Parse("#ffa657")), "expanded command displays shell token colors");
            Require(string.Concat(runs.Select(run => run.Text)) == command, "styling does not change the command");
            Require(commandBlock.Focus(NavigationMethod.Tab), "command remains selectable with the keyboard");
            commandBlock.SelectionStart = 0;
            commandBlock.SelectionEnd = command.Length;
            // The headless input platform can use Ctrl+C even on a macOS host.
            var copy = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(gesture => gesture.Key == Key.C);
            var modifiers = copy.KeyModifiers switch
            {
                KeyModifiers.Control => RawInputModifiers.Control,
                KeyModifiers.Meta => RawInputModifiers.Meta,
                _ => throw new InvalidOperationException("Unexpected headless copy shortcut.")
            };
            window.KeyPress(Key.C, modifiers, PhysicalKey.C, null);
            Pump(75);
            Require(await window.Clipboard!.TryGetTextAsync() == command, "copy returns the full command exactly");
            window.RequestedThemeVariant = ThemeVariant.Light;
            Pump(125);
            Require((commandBlock.Inlines!.OfType<Run>().First().Foreground as ISolidColorBrush)?.Color == Color.Parse("#8250df") &&
                    commandBlock.IsFocused && commandBlock.SelectionEnd == command.Length,
                "changing theme keeps focus and selection while updating syntax colors");
            var output = work.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.Classes.Contains("workOutput"));
            if (!ShowsPlainOutput()) Click(window, output, 270);
            Require(ShowsPlainOutput(), "terminal output remains plain and independent of command syntax");
            Click(window, output, 270);
            Require(!ShowsPlainOutput() && commandBlock.IsEffectivelyVisible, "output disclosure does not hide the command");

            bool ShowsPlainOutput() => work.GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                block.IsEffectivelyVisible && block.Text == "terminal output stays untouched" &&
                ShellCommandAppearance.GetSource(block) is null);
        }
        finally { window.Close(); }
    }
}
