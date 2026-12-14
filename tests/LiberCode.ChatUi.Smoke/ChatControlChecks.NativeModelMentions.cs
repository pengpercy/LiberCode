using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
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
        const string variantToken = "model:codex/GPT-6.1-Sol[1m]";
        const string markdown = "Use " + token + " here.\n\n| Delegate | Score |\n| --- | --- |\n| " + token +
            " | 9.5/10 |\n\nLiteral `" + token + "`, model:other/gpt-6.1, model:codex/unknown and pre" + token + "." +
            "\n\nTry (" + variantToken + ")." +
            "\n\nVariant " + variantToken + ";next." +
            "\n\nLiteral variant `" + variantToken + "` and [" + variantToken + "](https://example.com/models). " +
            "Unclosed model:codex/GPT-6.1-Sol[1m is literal.";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("mention-fixture", "Fixture", "Mentions", Selection);
        engine.AppendTurn(thread.ThreadId, "Compare", markdown, Selection);
        var vm = new MainWindowViewModel(engine) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var provider = new ProviderInstanceInfo("codex", ProviderDriverKind.Codex, "Fixture Codex", "", true, true,
            [new ModelDescriptor("gpt-6.1", "GPT-6.1", ProviderDriverKind.Codex, [], ""),
             new ModelDescriptor("GPT-6.1-Sol[1m]", "GPT-6.1 Sol 1M", ProviderDriverKind.Codex, [], "")]);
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
            var variantLine = blocks.Single(b => b.Inlines?.OfType<Run>().Any(r =>
                r.Text?.StartsWith("Try (", StringComparison.Ordinal) == true) == true);
            var variants = body.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
                AutomationProperties.GetName(b) == "Model GPT-6.1 Sol 1M. Show details").ToArray();
            Require(variants.Length == 2 && variants.Count(variantLine.IsVisualAncestorOf) == 1 &&
                variantLine.Inlines!.OfType<Run>().Select(r => r.Text).SequenceEqual(["Try (", ")."]),
                "the known [1m] model is one native chip and leaves the surrounding punctuation outside");
            Require(body.GetVisualDescendants().OfType<Button>().Any(b => b.Classes.Contains("chatWebLink") &&
                AutomationProperties.GetName(b) == variantToken) &&
                blocks.SelectMany(b => b.Inlines!.OfType<Run>()).Any(r =>
                    r.Text?.Contains("Unclosed model:codex/GPT-6.1-Sol[1m", StringComparison.Ordinal) == true),
                "the ordinary Markdown link and malformed text are not model chips");
            var delimited = blocks.Single(b => b.Inlines?.OfType<Run>().Any(r => r.Text == "Variant ") == true);
            Require(variants.Count(delimited.IsVisualAncestorOf) == 1 &&
                delimited.Inlines!.OfType<Run>().Last().Text == ";next.",
                "a no-space semicolon and following prose remain outside the known model chip");
            var variantChip = variants.Single(variantLine.IsVisualAncestorOf);
            variantChip.BringIntoView();
            Pump(90);
            Click(window, variantChip);
            Require(variantChip.Flyout is Flyout { IsOpen: true, Content: StackPanel variantDetails } &&
                variantDetails.Children.OfType<TextBlock>().Select(t => t.Text)
                    .SequenceEqual(["GPT-6.1 Sol 1M", "Fixture Codex", variantToken]),
                "native details reveal the whole model id with its brackets");
            variantChip.Flyout!.Hide();
            Pump(90);
            Require(variantLine.Focus(NavigationMethod.Tab), "the model reference is selectable with the keyboard");
            variantLine.SelectionStart = "Try (".Length;
            variantLine.SelectionEnd = variantLine.SelectionStart + 1;
            var copy = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(gesture => gesture.Key == Key.C);
            var modifiers = copy.KeyModifiers switch
            {
                KeyModifiers.Control => RawInputModifiers.Control,
                KeyModifiers.Meta => RawInputModifiers.Meta,
                _ => throw new InvalidOperationException("Unexpected headless copy shortcut.")
            };
            window.KeyPress(Key.C, modifiers, PhysicalKey.C, null);
            window.KeyRelease(Key.C, modifiers, PhysicalKey.C, null);
            Pump(90);
            var read = window.Clipboard!.TryGetTextAsync();
            for (var i = 0; i < 8 && !read.IsCompleted; i++) Pump(20);
            Require(read.IsCompletedSuccessfully && read.Result == variantToken,
                "native selection Copy returns exactly the whole raw model id");

            Require(before == (vm.SelectedProvider, vm.SelectedModel, vm.ComposerText) &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && engine.GetThread(thread.ThreadId)!.Turns.Count == 1,
                "opening model information does not switch models, send, edit or navigate");
        }
        finally { window.Close(); }
    }
}
