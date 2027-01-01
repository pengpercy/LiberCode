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
    internal static async Task NativeLoginWrapper29(bool dark)
    {
        var commandColor = Color.Parse(dark ? "#d2a8ff" : "#8250df");
        var numberColor = Color.Parse(dark ? "#79c0ff" : "#0550ae");
        var optionColor = Color.Parse(dark ? "#79c0ff" : "#0969da");
        var stringColor = Color.Parse(dark ? "#a5d6ff" : "#0a3069");
        var failures = new List<string>();
        await Check(NativeLoginWrapper29Source,
            [("/bin/bash", commandColor), ("-lc", optionColor), ("node", commandColor), ("-e", optionColor),
             (NativeLoginWrapper29Escaped, stringColor),
             ("log", commandColor), ("setTimeout", commandColor), ("'interrupt fixture tool started'", stringColor),
             ("30000", numberColor)], positive: true);
        // Exact original wrapper bytes and inert output must be copied in both
        // builds, even when a different wrapper or interpolation is refused.
        var ordinaryWrapper = NativeLoginWrapper29Source.Replace("/bin/bash", "bash", StringComparison.Ordinal);
        await Check(ordinaryWrapper, [(NativeLoginWrapper29Source[NativeLoginWrapper29Outer.Length..], stringColor)], positive: false);
        var interpolation = NativeLoginWrapper29Prefix + "console.log('$VALUE')" + NativeLoginWrapper29Suffix;
        await Check(interpolation, [(interpolation[NativeLoginWrapper29Outer.Length..], stringColor)], positive: false);
        Console.WriteLine("Native login wrapper29 mounted preflight: exact frozen escaped command plus two refused wrappers, real disclosures and physical clipboard copy preserve original recorded source and inert output.");
        Require(failures.Count == 0, "Native login wrapper29 mounted semantic gap: exact nested Node body or wrapper shell colors missing; " + string.Join(", ", failures));
        Console.WriteLine("Native login wrapper29 mounted accepted: raw nested quote boundaries, outer and inner shell colors, exact JS body colors and physical original-source copy preserved.");

        async Task Check(string command, (string Text, Color Color)[] expected, bool positive)
        {
            const string output = "Inert, already recorded output.";
            var item = new TurnActivityItem("inline-fixture", ActivityKind.Command, command, "", Time,
                CommandOutput: output, Lifecycle: TurnActivityLifecycle.Completed);
            var vm = new ChatTurnViewModel(new ChatTurnRecord("inline-turn", "Request", "Answer",
                "Fixture", "Offline", "", Time, [item], [], Execution: new(Selection, null, null), WorkLog: MakeWork(0)));
            var work = new TurnWorkLogView { DataContext = vm };
            var window = new Window { Width = 800, Height = 690, Content = new StackPanel { Children = { work } },
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
            window.Show();
            try
            {
                Pump(170);
                if (!vm.ShowWorkDetails) Click(window, work.FindControl<Button>("TurnWorkHeader")!);
                Pump(260);
                var group = work.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.IsEffectivelyVisible && b.Classes.Contains("workGroupHeader"));
                if (group?.DataContext is TurnActivityGroupViewModel { IsExpanded: false })
                {
                    Click(window, group);
                    Pump(200);
                }
                var step = work.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && b.Classes.Contains("workStep"));
                Click(window, step);
                Pump(210);
                var block = work.GetVisualDescendants().OfType<FindTextBlock>().Single(b =>
                    b.IsEffectivelyVisible && ShellCommandAppearance.GetSource(b) == command);
                var runs = block.Inlines!.OfType<Run>().ToArray();
                Require(step.DataContext is TurnActivityViewModel activity && activity.Item.Title == command &&
                    activity.Item.CommandOutput == output && string.Concat(runs.Select(run => run.Text)) == command,
                    "exact synthetic command owner, recorded output and native displayed source remain intact");
                Require(block.Focus(NavigationMethod.Tab), "recorded command remains selectable");
                block.SelectionStart = 0;
                block.SelectionEnd = command.Length;
                var copy = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(gesture => gesture.Key == Key.C);
                var modifiers = copy.KeyModifiers switch
                {
                    KeyModifiers.Control => RawInputModifiers.Control,
                    KeyModifiers.Meta => RawInputModifiers.Meta,
                    _ => throw new InvalidOperationException("Unexpected headless copy shortcut.")
                };
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Native headless clipboard unavailable.");
                await clipboard.SetTextAsync("clipboard sentinel");
                window.KeyPress(Key.C, modifiers, PhysicalKey.C, null);
                Pump(75);
                Require(await clipboard.TryGetTextAsync() == command,
                    "actual platform-copy gesture preserves full original command without decoding the quoted body");

                var missing = expected.Where(pair => !runs.Any(run => run.Text == pair.Text &&
                    (run.Foreground as ISolidColorBrush)?.Color == pair.Color)).Select(pair => pair.Text).ToArray();
                if (missing.Length != 0)
                {
                    // OLD oracle checks all real mounted preflights before reporting the
                    // first semantic failure. Refusal controls must pass in both builds.
                    if (positive)
                        failures.Add(command + " missing [" + string.Join("|", missing) + "]");
                    else
                        Require(false, "ordinary shell/refusal color control changed: " + command);
                }
            }
            finally { window.Close(); }
        }
    }
}
