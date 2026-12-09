using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeImageDraftRetention()
    {
        var engine = new InMemoryOrchestrationEngine();
        var first = engine.CreateThread("image-draft-retention", "Fixture", "First draft", Selection);
        var other = engine.CreateThread(first.ProjectId, "Fixture", "Independent draft", Selection);
        var model = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = first };
        var composer = new Composer { DataContext = model };
        var window = new Window { Width = 900, Height = 600, Content = composer };
        var a = Metadata("a.png", 1);
        var b = Metadata("b.png", 2);
        var elsewhere = Metadata("separate.png", 3);
        window.Show();
        try
        {
            Pump(110);
            // Native attachments join a separate tray rather than being inserted
            // into the prompt. Model a late metadata completion without clipboard or IO.
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Require(editor.Focus(), "the actual composer has focus before continued typing");
            window.KeyTextInput("Before ");
            window.KeyTextInput("yaz");
            Pump(40);
            var continuedCaret = editor.CaretIndex;
            Require(editor.Text == "Before yaz" && continuedCaret == "Before yaz".Length,
                "continued typing advances the native caret before attachment completion");
            model.Attachments.Add(a);
            Pump(80);
            AssertDraft(a);
            Require(editor.IsFocused && editor.CaretIndex == continuedCaret &&
                editor.SelectionStart == continuedCaret && editor.SelectionEnd == continuedCaret &&
                model.ComposerText == "Before yaz",
                "late attachment metadata changes the tray, never the current text or caret");
            window.KeyTextInput("maya");
            Pump(40);
            Require(editor.Text == "Before yazmaya" && model.ComposerText == editor.Text,
                "subsequent typing continues at the same native edit position");

            Open(other.ThreadId);
            AssertDraft();
            model.Attachments.Add(elsewhere);
            Pump(80);
            AssertDraft(elsewhere);
            Open(first.ThreadId);
            AssertDraft(a);
            model.Attachments.Add(b);
            Pump(80);
            AssertDraft(a, b);
            Open(other.ThreadId);
            AssertDraft(elsewhere);
            Open(first.ThreadId);
            AssertDraft(a, b);

            Click(window, Remove(b));
            AssertDraft(a);
            Open(other.ThreadId);
            AssertDraft(elsewhere);
            Open(first.ThreadId);
            AssertDraft(a);
            Click(window, Remove(a));
            Open(other.ThreadId);
            AssertDraft(elsewhere);
            Open(first.ThreadId);
            AssertDraft();
            Require(engine.GetThread(first.ThreadId)!.Turns.Count == 0 &&
                engine.GetThread(other.ThreadId)!.Turns.Count == 0 && !window.OwnedWindows.Any(),
                "draft display, switching and removing metadata never opens an image or sends a turn");
        }
        finally { window.Close(); }

        void Open(string threadId)
        {
            model.SelectThreadCommand.Execute(model.Threads.Single(thread => thread.ThreadId == threadId));
            Pump(100);
        }

        void AssertDraft(params ComposerAttachment[] expected)
        {
            Require(model.Attachments.Count == expected.Length &&
                model.Attachments.Select((image, index) => ReferenceEquals(image, expected[index])).All(matches => matches),
                "native draft restores the same ordered immutable attachment identities");
            var shown = composer.GetVisualDescendants().OfType<Button>().Where(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("attachmentClose")).ToArray();
            Require(shown.Length == expected.Length, "native composer renders exactly the current draft thumbnails");
            foreach (var attachment in expected)
            {
                var preview = composer.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, attachment) &&
                    AutomationProperties.GetName(button) == attachment.DisplayName);
                Require(attachment.IsImage && attachment.MimeType == "image/png" &&
                    attachment.Preview is null && preview.GetVisualDescendants().OfType<Image>().Single().Source is null,
                    "the visible draft keeps its labeled image metadata and has no fabricated or decoded bitmap");
            }
        }

        Button Remove(ComposerAttachment image) => composer.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && button.Classes.Contains("attachmentClose") &&
                ReferenceEquals(button.CommandParameter, image));

        static ComposerAttachment Metadata(string name, long size)
        {
            // No bytes, snapshot, or real path exist in this isolated fixture.
            var constructor = typeof(ComposerAttachment).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
            var image = (ComposerAttachment)constructor.Invoke(["", "fixture-" + name, name, "image/png", size, null, null]);
            GC.SuppressFinalize(image); // There is no temporary attachment file to delete.
            return image;
        }
    }
}
