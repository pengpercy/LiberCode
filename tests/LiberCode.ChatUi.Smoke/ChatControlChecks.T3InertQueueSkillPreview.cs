using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 CollapsedComposerPromptPreview.browser.test.tsx:31, native queued-row
    // subset only. The desktop's actual main editor has no collapsed touch mode.
    internal static void T3InertQueueSkillPreview()
    {
        const string source = "Compare with $review-pr please";
        const string matched = "Compare with Review PR please";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-scope", "Fixture", "Passive queue preview", Selection);
        // T3 QueuedRunsControl.browser.test.tsx:203. Exercise the actual desktop
        // queue row's text rather than only the inline preview formatter.
        const string fragment = "  retries: 3\n  timeout: 30";
        var indented = new QueuedPrompt(Guid.NewGuid(), Selection, new ComposerSubmission(fragment, [], Selection.InstanceId, []));
        var matching = Make(Selection.InstanceId);
        var unrelated = Make("other-fixture-instance");
        var vm = new MainWindowViewModel(engine, staticPreview: true)
        {
            ActiveThread = thread,
            IsQueueExpanded = true,
            ComposerText = "separate unsent editor",
        };
        var queues = (Dictionary<string, ObservableCollection<QueuedPrompt>>)typeof(MainWindowViewModel)
            .GetField("_queues", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        var fourth = new QueuedPrompt(Guid.NewGuid(), Selection, new ComposerSubmission("Last", [], Selection.InstanceId, []));
        queues[thread.ThreadId] = new ObservableCollection<QueuedPrompt> { indented, matching, unrelated, fourth };

        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 930, Height = 720, Content = composer };
        window.Show();
        try
        {
            Pump(320);
            var preview = Heading(indented, fragment);
            Require(preview.IsEffectivelyVisible && !preview.Focusable,
                "the native passive queue row preserves first-line indentation and the following line");
            var same = Heading(matching, matched);
            var other = Heading(unrelated, source);
            Require(same.IsEffectivelyVisible && other.IsEffectivelyVisible && !same.Focusable && !other.Focusable,
                "only matching saved scope gets the resolved skill caption; both captions are inert text");

            ToggleButton Disclosure() => composer.GetVisualDescendants().OfType<ToggleButton>()
                .Single(x => x.Name == "QueueDisclosure" && x.IsEffectivelyVisible);
            Click(window, Disclosure());
            WaitFor(() => !vm.IsQueueExpanded && Visible(indented) && Visible(matching) && !Visible(unrelated) && !Visible(fourth) &&
                composer.FindControl<TextBox>("MessageInput") is { IsEffectivelyVisible: true, Text: "separate unsent editor" },
                "collapsing four items keeps the first two, not the tail; it never hides the real composer input");
            Click(window, Disclosure());
            WaitFor(() => vm.IsQueueExpanded && Visible(fourth) && Visible(unrelated), "expanding restores the same tail");
            Require(Heading(matching, matched).IsEffectivelyVisible && Heading(unrelated, source).IsEffectivelyVisible &&
                Heading(indented, fragment).IsEffectivelyVisible && indented.Text == fragment &&
                matching.Text == source && unrelated.Text == source && vm.Attachments.Count == 0 &&
                engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "showing the native previews cannot modify either authored prompt, bind an attachment, or dispatch work");
        }
        finally { window.Close(); }

        bool Visible(QueuedPrompt item) => composer.GetVisualDescendants().OfType<TextBlock>()
            .Any(block => ReferenceEquals(block.DataContext, item) && block.IsEffectivelyVisible && block.Text == item.QueuePreviewText);
        TextBlock Heading(QueuedPrompt item, string text) => composer.GetVisualDescendants().OfType<TextBlock>()
            .Single(block => ReferenceEquals(block.DataContext, item) && block.Text == text);

        static QueuedPrompt Make(string sourceInstance) => new(Guid.NewGuid(), Selection,
            new ComposerSubmission(source, [], sourceInstance,
                [new ProviderComposerAction("review-pr", "Synthetic caption", IsSkill: true, DisplayName: "Review PR")]));
    }
}
