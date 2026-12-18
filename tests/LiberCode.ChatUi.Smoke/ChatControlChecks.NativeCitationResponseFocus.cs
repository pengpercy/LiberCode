using System.Reflection;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCitationResponseFocus()
    {
        const string answerText = "the cited answer";
        const string otherText = "not the cited answer";
        var engine = new InMemoryOrchestrationEngine();
        var created = engine.CreateThread("citation-focus-fixture", "Fixture", "Citation focus", Selection);
        var answer = engine.AppendTurn(created.ThreadId, "A question", answerText, Selection);
        var other = engine.AppendTurn(created.ThreadId, "Unrelated question", otherText, Selection);
        var workspace = CreateT3UiWorkspace(engine, engine.GetThread(created.ThreadId)!);
        var timeline = new MessagesTimeline { DataContext = workspace };
        var composer = new Composer { DataContext = workspace };
        var sentinel = new TextBox { Text = "Independent local input" };
        var layout = new Grid { RowDefinitions = new("*,Auto,Auto"), Children = { timeline, composer, sentinel } };
        Grid.SetRow(composer, 1);
        Grid.SetRow(sentinel, 2);
        var window = new Window { Width = 1050, Height = 730, Content = layout };
        var published = new List<string>();
        typeof(MainWindowViewModel).GetEvent("AssistantMessageRequested", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetAddMethod(nonPublic: true)!.Invoke(workspace, [(Action<string>)published.Add]);
        window.Show();
        window.Activate();
        try
        {
            Pump(250);
            Require(window.IsActive, "preflight: this native headless window really activated");
            var reference = new TurnReplyReference(created.ThreadId, answer.TurnId, answerText);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Require(editor.Focus() && editor.IsFocused, "preflight: actual Composer owns ordinary keyboard focus");
            workspace.ReplyDraft = reference with { Excerpt = "forged or no longer current" };
            Pump(130);
            ClickChip();
            Require(published.Count == 0 && workspace.AttachmentFeedback.Length > 0 && !IsFocusedResponse(answer.TurnId) &&
                !IsFocusedResponse(other.TurnId), "invalid citation focuses no assistant reply");
            workspace.ReplyDraft = reference;
            Pump(100);

            // A valid click would schedule a scroll; remove the source projection
            // before any jump callback runs. The other local response must not be
            // selected as a positional fallback.
            var source = workspace.ActiveTurns.Single(turn => turn.Record.TurnId == answer.TurnId);
            var sourceIndex = workspace.ActiveTurns.IndexOf(source);
            Require(editor.Focus(), "preflight: source-vanish guard starts outside the transcript");
            var beforeVanish = published.Count;
            workspace.OpenReplySourceCommand.Execute(reference);
            Require(published.Count == beforeVanish + 1 && published[^1] == answer.TurnId,
                "preflight: the exact citation was accepted before removing its owner");
            workspace.ActiveTurns.Remove(source);
            Pump(360);
            Require(!IsFocusedResponse(answer.TurnId) && !IsFocusedResponse(other.TurnId) && editor.IsFocused,
                "a citation whose owner vanished before realization cannot move focus");
            workspace.ActiveTurns.Insert(sourceIndex, source);
            Pump(220);

            // Reuse the same durable key with a different projected owner.
            // A scroll may still resolve the key, but must not focus its new body.
            var beforeReplace = published.Count;
            workspace.OpenReplySourceCommand.Execute(reference);
            Require(published.Count == beforeReplace + 1 && published[^1] == answer.TurnId,
                "preflight: the exact citation was accepted before replacing its owner");
            workspace.ActiveTurns[sourceIndex] = new ChatTurnViewModel(source.Record with
            {
                AssistantMarkdown = "Replacement for stale citation projection"
            });
            Pump(460);
            Require(editor.IsFocused && !IsFocusedResponse(answer.TurnId),
                "same-key projection replacement cannot acquire stale citation focus");
            workspace.ActiveTurns[sourceIndex] = source;
            Pump(200);
            Require(editor.Focus(), "preflight: initiating editor exists before a deliberate focus round trip");
            var priorRequests = published.Count;
            workspace.OpenReplySourceCommand.Execute(reference);
            Require(published.Count == priorRequests + 1 && sentinel.Focus() && sentinel.IsFocused &&
                editor.Focus() && editor.IsFocused, "preflight: accepted citation followed by real focus elsewhere and back");
            Pump(460);
            Require(editor.IsFocused && !IsFocusedResponse(answer.TurnId),
                "intervening focus round trip cancels pending citation focus even when the same editor is reacquired");
            Console.WriteLine("Native cited response focus ownership controls passed.");

            workspace.ReplyDraft = reference;
            Require(editor.Focus() && editor.IsFocused, "preflight: owned editor before successful physical citation");
            Pump(80);
            Require(workspace.ActiveThread?.ThreadId == created.ThreadId && Response(answer.TurnId) is { Focusable: false } found &&
                found.GetVisualDescendants().OfType<MarkdownBody>().Single().SourceText == answerText,
                "preflight: the exact cited answer currently has a real mounted response surface");
            Console.WriteLine("Native cited response focus physical preflight passed.");
            var beforePhysical = published.Count;
            ClickChip();
            Pump(630);
            Require(published.Count == beforePhysical + 1 && published[^1] == answer.TurnId,
                "preflight: physical valid chip reached the actual exact citation publisher");
            Console.WriteLine("Native cited response focus exact request accepted.");
            Require(IsFocusedResponse(answer.TurnId) && !IsFocusedResponse(other.TurnId),
                "Native citation reached the exact response but did not focus its response surface.");
            var target = Response(answer.TurnId)!;
            var peer = ControlAutomationPeer.CreatePeerForElement(target);
            Require(!target.IsTabStop && peer.GetAutomationControlType() == AutomationControlType.Text &&
                peer.GetName() == answerText && workspace.ActiveThread?.ThreadId == created.ThreadId &&
                engine.GetThread(created.ThreadId)!.Turns.Count == 2,
                "the cited native response has text automation metadata, no extra Tab stop, and sends nothing");
            Require(editor.Focus() && editor.IsFocused && !target.Focusable && !target.IsTabStop,
                "loss of citation focus restores the ordinary pointer and Tab behavior");
            Console.WriteLine("Native cited response focus and automation target passed.");

            Control? Response(string id) => timeline.GetVisualDescendants().OfType<Control>()
                .SingleOrDefault(control => control.Name == "SearchAssistantMessage" && control.IsEffectivelyVisible &&
                    control.DataContext is ChatTurnViewModel turn && turn.Record.TurnId == id);
            bool IsFocusedResponse(string id) => Response(id) is { } target &&
                ReferenceEquals(target, window.FocusManager?.GetFocusedElement());
            void ClickChip()
            {
                var chip = composer.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.OpenReplySourceCommand));
                var point = Center(chip, window);
                Require(window.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(chip, hit) || chip.IsVisualAncestorOf(hit)), "preflight: mounted citation chip receives the pointer");
                Click(window, chip);
            }
        }
        finally { window.Close(); }
    }
}
