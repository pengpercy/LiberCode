using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen packages/shared/src/codexArtifactTemplates.test.ts:51–55.
    internal static void NativeCodexArtifactTemplateDraft()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string metadata = """::artifact-template{artifact_kind="document" display_name="  Hello World  " skill_directory="/Users/test/.codex/skills/artifact-template-hello-world" skill_name="artifact-template-hello-world"}""";
        const string answer = "Here is a local template preview.\n\n" + metadata +
            "\n\nTemplate details.\n\nAnother detail.\n\nFinished.";
        const string original = "Write about otters";
        const string expected = original + " Create a document using this $artifact-template-hello-world about…";
        const string peerDraft = "Keep this independent conversation";
        var root = Directory.CreateTempSubdirectory("libercode-codex-template-draft-");
        MainWindow? window = null;
        MainWindowViewModel? workspace = null;
        try
        {
            var db = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:artifact-fixture", root.FullName);
            var first = store.CreateThread("artifact-fixture", "Local fixture", "Template owner", Selection);
            var second = store.CreateThread(first.ProjectId, "Local fixture", "Independent conversation", Selection);
            var turn = store.AppendTurn(first.ThreadId, "Show a template", answer, Selection,
                execution: new(Selection, null, null, Status: ThreadStatus.Completed));
            var bytes = "existing attachment\n"u8.ToArray();
            var file = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)),
                "notes.txt", "text/plain", bytes.Length);
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                Task.Run(async () =>
                {
                    using var payload = new MemoryStream(bytes, writable: false);
                    await store.QueuedFiles.SaveAsync(file, payload, deadline.Token);
                }, deadline.Token).GetAwaiter().GetResult();
            store.WriteComposerDraft(first.ThreadId, original, attachments: [file]);
            store.WriteComposerDraft(second.ThreadId, peerDraft);
            var originalGuard = store.ReadComposerDraftWriteGuard(first.ThreadId);

            var vm = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(row => row.ThreadId == first.ThreadId);
            window = new MainWindow { DataContext = vm, Width = 1240, Height = 820 };
            window.Show();
            window.Activate();
            var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
            var input = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            Await(() => vm.ActiveThread?.ThreadId == first.ThreadId && input.Text == original &&
                vm.Attachments.Count == 1 && timeline.GetVisualDescendants().OfType<FindTextBlock>().Any(block =>
                    block.IsEffectivelyVisible && block.Classes.Contains("codexArtifactTemplateLabel") &&
                    block.Text == "Hello World (Document template)"),
                "the real local Codex reply renders its template card next to the authored, attached SQLite draft");

            Button? action = null;
            for (var i = 0; i < 12 && action is null; i++)
            {
                action = timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.Name == "UseCodexArtifactTemplate" && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
                if (action is null) Pump(24);
            }
            if (action is null)
                throw new InvalidOperationException("the settled local Codex template must offer a native draft-only action");

            var exact = vm.ActiveTurns.Single(row => row.Record.TurnId == turn.TurnId);
            var markdown = action.FindAncestorOfType<MarkdownBody>()!;
            var keptPrefix = markdown.GetVisualDescendants().OfType<FindTextBlock>()
                .First(block => block.Classes.Contains("markdownProse"));
            var oldAction = action;
            var renderedRecord = exact.Record;
            // Start from the hydrated record the native body actually rendered,
            // not the AppendTurn return value from before SQLite serialization.
            // Only the settled tail changes; the renderer's reference list is
            // the very same object, not just an equivalent deserialized list.
            var revised = renderedRecord with { AssistantMarkdown = answer + "\n\nLate settled details." };
            var loaded = vm.Threads.Single(row => row.ThreadId == first.ThreadId);
            var replacement = loaded with { Turns = [revised] };
            // Simulate a newer local projection using the regular active-thread
            // revision path. It keeps the same turn model and native text body.
            vm.Threads[vm.Threads.IndexOf(loaded)] = replacement;
            vm.ActiveThread = replacement;
            Await(() => exact.Record.AssistantMarkdown == revised.AssistantMarkdown &&
                markdown.SourceText == revised.AssistantMarkdown &&
                !oldAction.IsAttachedToVisualTree() && CurrentAction() is not null,
                "a revised settled suffix retires the old template button and renders a current one");
            action = CurrentAction()!;
            Require(ReferenceEquals(vm.ActiveTurns.Single(row => row.Record.TurnId == turn.TurnId), exact) &&
                ReferenceEquals(exact.Record.ReferencedFiles, renderedRecord.ReferencedFiles),
                "the visible turn model and its native file references survive a text-only revision");
            Require(!ReferenceEquals(action, oldAction), "the valid template button is a fresh native instance");
            Require(ReferenceEquals(action.FindAncestorOfType<MarkdownBody>(), markdown),
                "the new action is in the same native Markdown body");
            Require(keptPrefix.IsAttachedToVisualTree() && markdown.IsVisualAncestorOf(keptPrefix),
                "the original ordinary prose prefix control is reused when only the settled tail changes");
            oldAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(store.ReadComposerDraftWriteGuard(first.ThreadId) == originalGuard && input.Text == original,
                "a retired template button cannot append even when the conversation and text are unchanged");

            Button? CurrentAction() => timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                b.Name == "UseCodexArtifactTemplate" && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);

            var dialog = new Window { Width = 320, Height = 180, Title = "Owned modal fixture" };
            var modal = dialog.ShowDialog(window);
            try
            {
                Await(() => dialog.IsVisible && !window.IsActive, "the owned modal has the active surface");
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(store.ReadComposerDraftWriteGuard(first.ThreadId) == originalGuard && input.Text == original,
                    "a background template button cannot append while an owned modal is visible");
            }
            finally
            {
                dialog.Close();
                window.Activate();
                Await(() => modal.IsCompleted && window.IsActive, "the same composer window is active again");
            }

            Require(ReferenceEquals(action.DataContext, exact), "the real button is owned by the rendered source row");
            action.DataContext = new ChatTurnViewModel(turn);
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(store.ReadComposerDraftWriteGuard(first.ThreadId) == originalGuard && input.Text == original,
                "a same-ID replacement row cannot append to the owned draft");
            action.ClearValue(StyledElement.DataContextProperty);
            Pump(25);

            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            peer.WriteComposerDraft(first.ThreadId, original);
            Click(window, action);
            Require(peer.ReadComposerDraft(first.ThreadId) == original &&
                peer.ReadFullComposerDraftState(first.ThreadId)!.Value.Attachments.Count == 0 &&
                input.Text == original && vm.Attachments.Count == 1 && vm.AttachmentFeedback.Length > 0,
                "a sibling write changing only stored attachment metadata blocks the action without editing either draft");
            peer.WriteComposerDraft(first.ThreadId, original, attachments: [file]);

            var hit = window.InputHitTest(Center(action, window)) as Visual;
            Require(hit is not null && (ReferenceEquals(hit, action) || action.IsVisualAncestorOf(hit)),
                "the real visible template action owns the pointer hit");
            Click(window, action);
            Await(() => vm.ComposerText == expected && input.Text == expected && input.IsFocused &&
                input.SelectionStart == expected.Length && input.SelectionEnd == expected.Length,
                "click appends the exact frozen text, then focuses the actual input at its end without replacing the authored prompt");
            var saved = store.ReadComposerDraftWriteGuard(first.ThreadId);
            Require(saved == (originalGuard with { Body = expected }) && vm.Attachments.Count == 1 &&
                store.ReadFullComposerDraftState(first.ThreadId)!.Value.Attachments.SequenceEqual([file]) &&
                File.ReadAllBytes(store.QueuedFiles.PathFor(file)).SequenceEqual(bytes),
                "exact SQLite body changes; existing attachment bytes and metadata do not");
            Require(!vm.ComposerText.Contains("/Users/test", StringComparison.Ordinal),
                "the synthetic declared skill directory is never added to the text");

            Click(window, action);
            Require(store.ReadComposerDraftWriteGuard(first.ThreadId) == saved && input.IsFocused,
                "a repeated action does not duplicate the ending and still focuses the input");

            vm.ActiveThread = vm.Threads.Single(row => row.ThreadId == second.ThreadId);
            Await(() => input.Text == peerDraft, "the independent conversation is active");
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(peer.ReadComposerDraft(second.ThreadId) == peerDraft && peer.ReadComposerDraft(first.ThreadId) == expected,
                "a late click on the old owner cannot append in either conversation");

            Require(peer.GetThread(first.ThreadId)!.Turns.Count == 1 && peer.GetThread(second.ThreadId)!.Turns.Count == 0 &&
                peer.ReadComposerQueue().Count == 0,
                "the action never starts a provider turn or queues a prompt");
            Console.WriteLine("Native Codex artifact template: exact draft append, focus, repeated and stale source isolation.");

            static void Await(Func<bool> until, string complaint)
            {
                for (var i = 0; i < 100 && !until(); i++) Pump(30);
                Require(until(), complaint);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            root.Delete(recursive: true);
        }
    }
}
