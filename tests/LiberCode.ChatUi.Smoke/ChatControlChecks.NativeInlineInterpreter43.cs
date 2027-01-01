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
    internal static async Task NativeInlineInterpreter43(bool dark)
    {
        var commandColor = Color.Parse(dark ? "#d2a8ff" : "#8250df");
        var numberColor = Color.Parse(dark ? "#79c0ff" : "#0550ae");
        var keywordColor = Color.Parse(dark ? "#ff7b72" : "#cf222e");
        var stringColor = Color.Parse(dark ? "#a5d6ff" : "#0a3069");
        var failures = new List<string>();
        await Check("python3 -c 'print(1)'",
            [("'", stringColor), ("print", commandColor), ("1", numberColor)]);
        await Check("node --eval \"process.exit(0)\"",
            [("\"", stringColor), ("exit", commandColor), ("0", numberColor)]);
        await Check("sqlite3 app.db \"select * from users\"",
            [("\"", stringColor), ("select", keywordColor), ("*", keywordColor), ("from", keywordColor)]);
        // Exact frozen ordinary non-script controls; retain literal quote coloring instead
        // of applying interpreter-body coloring to script files or shell pipelines.
        await Check("python3 build.py <<EOF\ndata\nEOF", []);
        await Check("rg -n \"foo\" src && git status", [("\"foo\"", stringColor)]);
        await Check("bun run dev -p 3000", [("3000", numberColor)]);
        await Check("pwsh ./build.ps1 -c Release", [("-c", Color.Parse(dark ? "#79c0ff" : "#0969da"))]);
        await Check("python3 -c 'print(1)' && echo x", [("'print(1)'", stringColor)]);
        await Check("python3 -c \"print($VALUE)\"", [("\"print($VALUE)\"", stringColor)]);
        Console.WriteLine("Native inline interpreter43 preflight: nine real mounted work-log disclosures and platform-copy gestures retained exact synthetic commands and inert recorded output.");
        Require(failures.Count == 0, "Native inline interpreter43 semantic gap: exact direct literal Python, Node and SQLite body grammar missing; " + string.Join(", ", failures));
        Console.WriteLine("Native inline interpreter43 accepted: three exact direct body grammars, six unchanged shell/refusal controls, original source and copied command preserved.");

        async Task Check(string command, (string Text, Color Color)[] expected)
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
                    if (command is "python3 -c 'print(1)'" or "node --eval \"process.exit(0)\"" or
                        "sqlite3 app.db \"select * from users\"")
                        failures.Add(command + " missing [" + string.Join("|", missing) + "]");
                    else
                        Require(false, "ordinary shell/refusal color control changed: " + command);
                }
            }
            finally { window.Close(); }
        }
    }
}
