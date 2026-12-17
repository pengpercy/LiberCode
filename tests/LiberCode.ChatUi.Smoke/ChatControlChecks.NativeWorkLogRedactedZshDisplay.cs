using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkLogRedactedZshDisplay(bool dark)
    {
        const string body = """curl -H "Authorization: Bearer [REDACTED_SECRET]" https://example.com""";
        const string raw = "/bin/zsh -lc '" + body + "'";
        const string output = "Inert, already recorded output.";
        var item = new TurnActivityItem("wrapper-fixture", ActivityKind.Command, raw, "", Time,
            CommandOutput: output, Lifecycle: TurnActivityLifecycle.Completed);
        var vm = new ChatTurnViewModel(new ChatTurnRecord("wrapper-turn", "Request", "Answer",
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
                b.IsEffectivelyVisible && ShellCommandAppearance.GetSource(b) is not null);
            var rendered = string.Concat(block.Inlines!.OfType<Run>().Select(run => run.Text));
            Require(step.DataContext is TurnActivityViewModel activity && activity.Item.Title == raw &&
                activity.Item.CommandOutput == output && rendered.Length > 0,
                "the mounted work log owns the exact synthetic command and its recorded output");
            Console.WriteLine("W1087 native preflight: opened the exact recorded command and inert output.");
            Console.WriteLine("W1087 native mounted text: " + rendered);
            Require(rendered == body,
                "W1087 red: the expanded work log must display the intact redacted Zsh body.");
            Console.WriteLine("Native work log redacted Zsh display: literal redaction and original record preserved.");
        }
        finally { window.Close(); }
    }
}
