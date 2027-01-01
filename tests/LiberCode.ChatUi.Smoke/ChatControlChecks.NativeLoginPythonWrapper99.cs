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
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen embeddedScripts.test.ts:99–105 runtime text, never a command to execute.
    private const string LoginPython99Outer = "bash -lc ";
    private const string LoginPython99Inner = "python3 -c ";
    private const string LoginPython99Quote = "\"";
    private const string LoginPython99Single = "'";
    private const string LoginPython99Prefix = LoginPython99Outer + LoginPython99Quote + LoginPython99Inner + LoginPython99Single;
    private const string LoginPython99Body = "print(1)";
    private const string LoginPython99Suffix = LoginPython99Single + LoginPython99Quote;
    private const string LoginPython99Source = LoginPython99Prefix + LoginPython99Body + LoginPython99Suffix;

    internal static void NativeLoginPythonWrapper99Lexical()
    {
        Require(LoginPython99Source == "bash -lc \"python3 -c 'print(1)'\"" &&
            LoginPython99Source.Length == 32 && LoginPython99Prefix.Length == 22 &&
            LoginPython99Source.AsSpan(22, 8).SequenceEqual(LoginPython99Body) &&
            LoginPython99Source.AsSpan(30).SequenceEqual(LoginPython99Suffix),
            "exact frozen three raw grammar spans with original single and double quote delimiters");
        var ordinary = ShellCommandHighlight.Tokenize(LoginPython99Source, escapeControls: false).ToArray();
        var actual = ShellCommandHighlight.Analyze(LoginPython99Source);
        var expected = ShellCommandHighlight.Tokenize(LoginPython99Outer, escapeControls: false)
            .Append(new(LoginPython99Quote, ShellCommandTokenKind.String))
            .Concat(ShellCommandHighlight.Tokenize(LoginPython99Inner, escapeControls: false))
            .Append(new(LoginPython99Single, ShellCommandTokenKind.String))
            .Concat(new ShellCommandToken[]
            {
                new("print", ShellCommandTokenKind.Command), new("(", ShellCommandTokenKind.Plain),
                new("1", ShellCommandTokenKind.Number), new(")", ShellCommandTokenKind.Plain)
            })
            .Append(new(LoginPython99Single, ShellCommandTokenKind.String))
            .Append(new(LoginPython99Quote, ShellCommandTokenKind.String)).ToArray();
        Require(actual.Language == ShellCommandDisplayLanguage.ShellScript &&
            actual.Tokens.SequenceEqual(ShellCommandHighlight.Tokenize(LoginPython99Source)) &&
            string.Concat(actual.Tokens.Select(token => token.Text)) == LoginPython99Source &&
            string.Concat(ordinary.Select(token => token.Text)) == LoginPython99Source &&
            string.Concat(expected.Select(token => token.Text)) == LoginPython99Source &&
            ordinary.Any(token => token.Kind == ShellCommandTokenKind.String &&
                token.Text == LoginPython99Quote + LoginPython99Inner + LoginPython99Single + LoginPython99Body + LoginPython99Suffix),
            "original raw source is intact and ordinary internal Markdown shell grammar retains its whole quoted token");
        var offset = 0;
        foreach (var token in actual.Tokens)
        {
            Require(token.Text.Length > 0 && LoginPython99Source.AsSpan(offset, token.Text.Length).SequenceEqual(token.Text),
                "every actual displayed token owns exact contiguous source code units");
            offset += token.Text.Length;
        }
        Require(offset == LoginPython99Source.Length, "all exact frozen raw quote/body source preserved");

        string Wrap(string body) => LoginPython99Prefix + body + LoginPython99Suffix;
        string[] refusals =
        [
            LoginPython99Source.Replace("bash", "/bin/bash", StringComparison.Ordinal),
            LoginPython99Source.Replace("-lc", "-c", StringComparison.Ordinal),
            LoginPython99Source.Replace("python3", "python", StringComparison.Ordinal),
            LoginPython99Source.Replace("python3 -c", "python3  -c", StringComparison.Ordinal),
            " " + LoginPython99Source,
            LoginPython99Source + " ",
            LoginPython99Source + " extra",
            LoginPython99Source[..^1],
            Wrap(""), Wrap("   "), Wrap("print($VALUE)"), Wrap("print(`value)"),
            Wrap("print('x')"), Wrap("print(\"x\")"), Wrap("print(a\\b)"),
            Wrap("print(1);print(2)"), Wrap("print(1) | echo x"), Wrap("print(1) && echo x"),
            Wrap("print(../a)"), Wrap("print(1\n)"), Wrap("print(1\u0007)"),
            Wrap("print(1\u202E)"), Wrap("print(日本語)"),
            NativeLoginWrapper29Source.Replace("/bin/bash", "bash", StringComparison.Ordinal)
        ];
        Require(refusals.Length == 24, "exact narrow refusal inventory includes prior :29 ordinary-bash Node rejection");
        foreach (var source in refusals) Unchanged(source);
        Unchanged(Wrap(new string(' ', 9000) + "1"));
        Unchanged(Wrap(string.Concat(Enumerable.Repeat("1+", 1200)) + "1"));
        Console.WriteLine("Native login Python wrapper99 lexical preflight: exact frozen shell/Python/shell raw spans and complete offsets, twenty-four unchanged refusals including prior bare-bash Node, two budget fallbacks.");
        if (actual.Tokens.SequenceEqual(ordinary) && actual.Tokens.Any(token => token.Kind == ShellCommandTokenKind.String &&
            token.Text.Contains(LoginPython99Body, StringComparison.Ordinal)))
            Console.WriteLine("Native login Python wrapper99 lexical old outcome: exact inner Python body remains a single ordinary shell-quoted wrapper token.");
        Require(actual.Tokens.SequenceEqual(expected),
            "Native login Python wrapper99 lexical semantic gap: exact nested Python body must use its own passive grammar while outer shell quote and raw text remain original.");
        Console.WriteLine("Native login Python wrapper99 lexical accepted: exact frozen nested Python token spans, original shell quotes and raw source, twenty-four refusals and two budgets unchanged.");

        static void Unchanged(string source)
        {
            var baseline = ShellCommandHighlight.Tokenize(source, escapeControls: true).ToArray();
            var shown = ShellCommandHighlight.Analyze(source);
            Require(shown.Language == ShellCommandDisplayLanguage.ShellScript && baseline.SequenceEqual(shown.Tokens) &&
                shown.Tokens.SequenceEqual(ShellCommandHighlight.Tokenize(source)) &&
                string.Concat(baseline.Select(token => token.Text)) == string.Concat(shown.Tokens.Select(token => token.Text)),
                "unsupported literal shape retains existing visible-control shell lexer without interpretation");
        }
    }

    internal static async Task NativeLoginPythonWrapper99(bool dark)
    {
        var commandColor = Color.Parse(dark ? "#d2a8ff" : "#8250df");
        var numberColor = Color.Parse(dark ? "#79c0ff" : "#0550ae");
        var optionColor = Color.Parse(dark ? "#79c0ff" : "#0969da");
        var stringColor = Color.Parse(dark ? "#a5d6ff" : "#0a3069");
        var missing = new List<string>();
        var oldWhole = await Check(LoginPython99Source,
            [("bash", commandColor), ("-lc", optionColor), ("python3", commandColor), ("-c", optionColor),
             (LoginPython99Quote, stringColor), (LoginPython99Single, stringColor),
             ("print", commandColor), ("1", numberColor)], positive: true);
        var differentOuter = LoginPython99Source.Replace("bash", "/bin/bash", StringComparison.Ordinal);
        await Check(differentOuter, [(differentOuter[("/bin/bash -lc ").Length..], stringColor)], positive: false);
        var substitution = LoginPython99Prefix + "print($VALUE)" + LoginPython99Suffix;
        await Check(substitution, [(substitution[LoginPython99Outer.Length..], stringColor)], positive: false);
        Console.WriteLine("Native login Python wrapper99 mounted preflight: exact frozen literal command plus two refused wrappers, actual work-log disclosures and physical Copy keep complete original source and inert recorded output.");
        if (oldWhole && missing.Contains("print") && missing.Contains("1"))
            Console.WriteLine("Native login Python wrapper99 mounted old outcome: actual entire inner Python body is rendered in the shell string color; Python name and number runs are absent.");
        Require(missing.Count == 0,
            "Native login Python wrapper99 mounted semantic gap: exact inner Python passive name/number and original outer/inner shell tokens must render separately.");
        Console.WriteLine("Native login Python wrapper99 mounted accepted: exact frozen inner Python body colors, original shell quote boundaries, raw physical Copy and two refused wrapper controls retained.");

        async Task<bool> Check(string source, (string Text, Color Color)[] expected, bool positive)
        {
            const string output = "Inert, already recorded output.";
            const string itemId = "python-wrapper99-fixture";
            var item = new TurnActivityItem(itemId, ActivityKind.Command, source, "", Time,
                CommandOutput: output, Lifecycle: TurnActivityLifecycle.Completed);
            var vm = new ChatTurnViewModel(new ChatTurnRecord("python-wrapper99-turn", "Request", "Answer",
                "Fixture", "Offline", "", Time, [item], [], Execution: new(Selection, null, null), WorkLog: MakeWork(0)));
            var work = new TurnWorkLogView { DataContext = vm };
            var window = new Window { Width = 800, Height = 690, Content = new StackPanel { Children = { work } },
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
            window.Show();
            try
            {
                Pump(170);
                if (!vm.ShowWorkDetails) Press(work.FindControl<Button>("TurnWorkHeader")!);
                WaitFor(() => vm.ShowWorkDetails && work.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.IsEffectivelyVisible && (button.Classes.Contains("workGroupHeader") || button.Classes.Contains("workStep"))),
                    "actual recorded work disclosure has mounted its own group or step");
                var group = work.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader"));
                if (group?.DataContext is TurnActivityGroupViewModel { IsExpanded: false }) Press(group);
                Button? step = null;
                WaitFor(() => (step = work.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("workStep"))) is not null,
                    "actual recorded step has mounted through the current disclosure");
                var currentStep = step ?? throw new InvalidOperationException("Actual recorded step did not mount.");
                var activity = currentStep.DataContext as TurnActivityViewModel
                    ?? throw new InvalidOperationException("Actual recorded step has no activity owner.");
                Require(activity.Item.Id == itemId && activity.Item.Title == source && activity.Item.CommandOutput == output,
                    "actual exact inert completed recorded step owns original source and output");
                Press(currentStep);
                FindTextBlock? expandedCommand = null;
                FindTextBlock? expandedOutput = null;
                WaitFor(() => activity.ShowActivityDetails &&
                    (expandedCommand = work.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(text =>
                        text.IsEffectivelyVisible && text.Bounds.Width > 0 && text.Bounds.Height > 0 &&
                        ReferenceEquals(text.DataContext, activity) && ShellCommandAppearance.GetSource(text) == source)) is not null &&
                    (expandedOutput = work.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(text =>
                        text.IsEffectivelyVisible && text.Bounds.Width > 0 && text.Bounds.Height > 0 &&
                        ReferenceEquals(text.DataContext, activity) && text.WorkLogOutput == output && text.Text == output)) is not null,
                    "actual same-owner recorded command and inert output text are mounted after physical disclosure");
                var block = expandedCommand ?? throw new InvalidOperationException("Actual command did not mount.");
                var outputBlock = expandedOutput ?? throw new InvalidOperationException("Actual output did not mount.");
                var inlines = block.Inlines ?? throw new InvalidOperationException("Actual expanded command has no colored native runs.");
                var runs = inlines.OfType<Run>().ToArray();
                Require(ReferenceEquals(work.DataContext, vm) && ReferenceEquals(currentStep.DataContext, activity) &&
                    ReferenceEquals(block.DataContext, activity) && ReferenceEquals(outputBlock.DataContext, activity) &&
                    activity.Item.Id == itemId && activity.Item.Title == source && activity.Item.CommandOutput == output &&
                    outputBlock.IsEffectivelyVisible && outputBlock.WorkLogOutput == output && outputBlock.Text == output &&
                    string.Concat(runs.Select(run => run.Text)) == source && block.TextLength == source.Length,
                    "actual exact completed inert command owner and recorded output, original native text unchanged");
                Require(block.Focus(NavigationMethod.Tab) && block.IsFocused, "recorded native command remains selectable");
                block.SelectionStart = 0;
                block.SelectionEnd = source.Length;
                var modifiers = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(gesture => gesture.Key == Key.C).KeyModifiers switch
                {
                    KeyModifiers.Control => RawInputModifiers.Control,
                    KeyModifiers.Meta => RawInputModifiers.Meta,
                    _ => throw new InvalidOperationException("Unexpected native Copy shortcut.")
                };
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated native clipboard.");
                await clipboard.SetTextAsync("clipboard sentinel");
                window.KeyPress(Key.C, modifiers, PhysicalKey.C, null);
                window.KeyRelease(Key.C, modifiers, PhysicalKey.C, null);
                Pump(75);
                Require(await clipboard.TryGetTextAsync() == source && vm.Record.Activities.Single() == item,
                    "actual physical platform Copy preserves entire original quoted command and immutable recorded output");

                var absent = expected.Where(pair => !runs.Any(run => run.Text == pair.Text &&
                    (run.Foreground as ISolidColorBrush)?.Color == pair.Color)).Select(pair => pair.Text).ToArray();
                if (positive) missing.AddRange(absent);
                else Require(absent.Length == 0, "ordinary refused wrapper retains its exact native shell string color");
                return runs.Any(run => run.Text == source[LoginPython99Outer.Length..] &&
                    (run.Foreground as ISolidColorBrush)?.Color == stringColor);

                void Press(Button button)
                {
                    Point? at = null;
                    WaitFor(() =>
                    {
                        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled ||
                            button.Bounds.Width <= 0 || button.Bounds.Height <= 0) return false;
                        foreach (var y in new[] { .5, .25, .75 })
                        foreach (var x in new[] { .5, .25, .75 })
                            if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is { } point &&
                                OwnsHit(point))
                            { at = point; return true; }
                        return false;
                    }, "actual mounted work disclosure button owns measured physical pointer");
                    var p = at ?? throw new InvalidOperationException("Actual work disclosure is not hit-testable.");
                    window.MouseMove(p);
                    WaitFor(() => !window.OpenedPopups.Any(popup => popup.IsLightDismissEnabled || popup.Child is ToolTip) &&
                        OwnsHit(p), "ordinary hover leaves no popup over the actual work disclosure");
                    window.MouseDown(p, MouseButton.Left);
                    window.MouseUp(p, MouseButton.Left);
                    Pump(120);

                    bool OwnsHit(Point point) => window.InputHitTest(point) is Visual hit &&
                        (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit));
                }
            }
            finally { window.Close(); }
        }
    }
}
