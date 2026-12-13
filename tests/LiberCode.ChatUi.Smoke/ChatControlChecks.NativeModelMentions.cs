using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeModelMentions()
    {
        const string token = "model:codex/gpt-6.1";
        const string markdown = "Use " + token + " here.\n\n| Delegate | Score |\n| --- | --- |\n| " + token +
            " | 9.5/10 |\n\nLiteral `" + token + "`, model:other/gpt-6.1, model:codex/unknown and pre" + token + ".";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("mention-fixture", "Fixture", "Mentions", Selection);
        engine.AppendTurn(thread.ThreadId, "Compare", markdown, Selection);
        var vm = new MainWindowViewModel(engine) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var provider = new ProviderInstanceInfo("codex", ProviderDriverKind.Codex, "Fixture Codex", "", true, true,
            [new ModelDescriptor("gpt-6.1", "GPT-6.1", ProviderDriverKind.Codex, [], "")]);
        typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
        var before = (vm.SelectedProvider, vm.SelectedModel, vm.ComposerText);
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 850, Height = 650, DataContext = vm, Content = timeline };
        window.Show();
        try
        {
            Pump(260);
            var body = timeline.GetVisualDescendants().OfType<MarkdownBody>()
                .Single(b => b.IsEffectivelyVisible && b.SourceText.Contains("| Delegate | Score |", StringComparison.Ordinal));
            var blocks = body.GetVisualDescendants().OfType<FindTextBlock>().Where(b => b.IsEffectivelyVisible).ToArray();
            var paragraph = blocks.Single(b => b.Inlines?.OfType<Run>().Any(r => r.Text?.StartsWith("Use ", StringComparison.Ordinal) == true) == true);
            var cells = blocks.Where(b => b.Parent is Border { Parent: Grid } cell && Grid.GetRow(cell) == 1 && Grid.GetColumn(cell) == 0).ToArray();
            Require(cells.Length == 1 && vm.SessionProviders.Single().InstanceId == "codex",
                "the actual chat paragraph and first Markdown table cell have an inert project provider catalogue");
            static Button[] Chips(Control parent) => parent.GetVisualDescendants().OfType<Button>().Where(b =>
                b.IsEffectivelyVisible && AutomationProperties.GetName(b) == "Model GPT-6.1. Show details").ToArray();
            Require(Chips(paragraph).Length == 1 && Chips(cells[0]).Length == 1 && Chips(body).Length == 2,
                "the native paragraph and table cell each expose one model details button");
            var cell = cells[0];
            var chip = Chips(cell).Single();
            Require(chip.Content is TextBlock { Text: "GPT-6.1" } &&
                    cell.Inlines!.OfType<Run>().All(run => run.Text?.Contains(token, StringComparison.Ordinal) != true) &&
                    blocks.SelectMany(b => b.Inlines!.OfType<Run>()).Any(r => r.Text?.Contains("model:other/gpt-6.1, model:codex/unknown and pre" + token, StringComparison.Ordinal) == true),
                "the cell hides the raw reference while unknown providers, models and embedded words stay literal");
            Click(window, chip);
            Require(chip.Flyout is Flyout { IsOpen: true, Content: StackPanel details } &&
                    details.Children.OfType<TextBlock>().Select(t => t.Text).SequenceEqual(["GPT-6.1", "Fixture Codex", token]),
                "the real cell click shows the local provider, model and exact source");
            chip.Flyout!.Hide();
            Pump(100);
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            cell.FindQuery = token;
            var matches = (Array)typeof(FindTextBlock).GetMethod("FindSpans", hidden)!.Invoke(cell, null)!;
            cell.SelectionStart = 0;
            cell.SelectionEnd = 1;
            Require(matches.Length == 1 && (string?)typeof(FindTextBlock).GetMethod("CopyText", hidden)!.Invoke(cell, null) == token,
                "find and native selection copy retain the exact source of the one-position model chip");
            Require(before == (vm.SelectedProvider, vm.SelectedModel, vm.ComposerText) &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && engine.GetThread(thread.ThreadId)!.Turns.Count == 1,
                "opening model information does not switch models, send, edit or navigate");
        }
        finally { window.Close(); }
    }
}
