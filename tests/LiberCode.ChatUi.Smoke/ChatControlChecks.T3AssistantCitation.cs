using System.Reflection;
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
    private static void T3NativeAssistantCitation()
    {
        const string quote = "Use cache keys and 日本語 🚀 (a & b).\nA second line: $& $1 $$";
        const string authored = "[Assistant quote](t3-citation://v2/a/b/c?text=quote&start=0&end=5&prefix=&suffix=)";
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture", "Fixture", "Native reply", Selection);
        var answer = engine.AppendTurn(thread.ThreadId, "First question", quote, Selection);
        var other = engine.CreateThread("fixture", "Fixture", "Foreign reply", Selection);
        var otherAnswer = engine.AppendTurn(other.ThreadId, "Other question", "Not the current thread", Selection);
        var vm = CreateT3UiWorkspace(engine, engine.GetThread(thread.ThreadId)!);
        var composer = new Composer { DataContext = vm };
        const string legacy = "[Legacy quote](t3-citation://v1/a/b/c?text=A+quote+%26+a+newline.%0A&start=0&end=21&prefix=&suffix=+Next.)";
        var rendered = new MarkdownBody { SourceText = authored + " " + legacy, OpenChatLinksExternally = true };
        var window = new Window { Width = 920, Height = 680,
            Content = new DockPanel { Children = { rendered, composer } } };
        DockPanel.SetDock(rendered, Dock.Top);
        var browser = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, browser.Add);
        var jumps = new List<string>();
        var jumpEvent = typeof(MainWindowViewModel).GetEvent("AssistantMessageRequested", BindingFlags.Instance | BindingFlags.NonPublic)!;
        jumpEvent.GetAddMethod(nonPublic: true)!.Invoke(vm, new object[] { (Action<string>)jumps.Add });
        window.Show();
        try
        {
            Pump(150);
            var displayed = rendered.GetVisualDescendants().OfType<FindTextBlock>().Single();
            Require(string.Concat(displayed.Inlines!.OfType<Run>().Select(run => run.Text)) == "Assistant quote Legacy quote" &&
                !displayed.Inlines!.OfType<InlineUIContainer>().Any() && browser.Count == 0,
                "unsupported and legacy citation markup can display a label but cannot navigate or load a file");
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            editor.Text = authored;
            var begin = typeof(MainWindowViewModel).GetMethod("BeginReply", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Require(begin.Invoke(vm, new object[] { vm.ActiveTurns.Single() }) is true, "existing assistant reply action binds a local response");
            var known = vm.ReplyDraft!;
            Require(known.ThreadId == thread.ThreadId && known.TurnId == answer.TurnId &&
                known.Excerpt == quote, "native quote keeps visible Unicode, line break and literal replacement tokens");
            Pump(120);
            var chip = composer.GetVisualDescendants().OfType<Button>()
                .Single(control => control.IsEffectivelyVisible && ReferenceEquals(control.Command, vm.OpenReplySourceCommand));
            Require(chip.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == quote),
                "native chip displays the exact plain excerpt");
            Click(window, chip);
            Require(jumps.SequenceEqual([answer.TurnId]), "known assistant chip reaches exact local source");

            vm.ReplyDraft = known with { Excerpt = "Forged text for the same source" };
            Pump(100);
            Click(window, chip);
            vm.ReplyDraft = new(other.ThreadId, otherAnswer.TurnId, "Not the current thread");
            Pump(100);
            Click(window, chip);
            Require(jumps.SequenceEqual([answer.TurnId]) && vm.AttachmentFeedback.Length > 0 &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && editor.Text == authored &&
                engine.GetThread(thread.ThreadId)!.Turns.Count == 1 && engine.GetThread(other.ThreadId)!.Turns.Count == 1,
                "a forged or foreign assistant chip never navigates, expands unsupported typed text, or sends a prompt");
        }
        finally { window.Close(); }
        Console.WriteLine("Assistant citations: real native reply chip and exact stored local source; foreign, forged and URI text are not trusted.");
    }
}
