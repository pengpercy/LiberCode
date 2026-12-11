using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMarkdownAttachmentFind()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-native-markdown-find-");
        try
        {
            using var db = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.db"));
            const string markdown = "# Notes\n\nThe **quarter**master signs.\n\nA second quartermaster waits.\n\n" +
                "![local alt](missing.png)\n\n[External label](https://example.invalid/)\n";
            var bytes = Encoding.UTF8.GetBytes(markdown);
            var root = temp.CreateSubdirectory("attachments");
            var owned = root.CreateSubdirectory(Convert.ToHexString(SHA256.HashData(bytes)));
            var path = Path.Combine(owned.FullName, "notes.md");
            File.WriteAllBytes(path, bytes);
            var thread = db.CreateThread("markdown-find-fixture", "Fixture", "Notes fixture", Selection);
            db.AppendTurn(thread.ThreadId, "Read the notes", "Here they are.", Selection,
                attachments: [new MessageAttachment("notes.md", "text/markdown", path)]);
            var restored = db.GetThread(thread.ThreadId)!;
            var vm = new MainWindowViewModel(db, staticPreview: true) { ActiveThread = restored };
            vm.ActiveTurns[0] = new ChatTurnViewModel(restored.Turns.Single(), root.FullName);
            var timeline = new MessagesTimeline { DataContext = vm };
            var owner = new Window { Content = timeline, Width = 920, Height = 700 };
            try
            {
                owner.Show();
                Pump(250);
                var card = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("sentAttachment") &&
                    button.DataContext is SentAttachmentViewModel { Name: "notes.md" });
                Require(card.Classes.Contains("markdownAttachmentPreview"),
                    "the actual sent Markdown card offers an owned local preview, not the OS launcher");
                Click(owner, card, settleMs: 0);
                Click(owner, card, settleMs: 220);
                var preview = owner.OwnedWindows.Single(child => child.IsVisible && child.Name == "MarkdownAttachmentPreview");
                var toggle = Named<Button>("MarkdownSourceToggle");
                var body = Named<MarkdownBody>("AttachmentMarkdownBody");
                var source = Named<TextBox>("AttachmentMarkdownSource");
                var find = Named<TextBox>("MarkdownFileFind");
                var count = Named<TextBlock>("MarkdownFindCount");
                Require(body.IsEffectivelyVisible && !source.IsEffectivelyVisible, "the sent attachment starts rendered");
                Require(body.GetVisualDescendants().OfType<FindTextBlock>().Any(block => block.IsEffectivelyVisible &&
                    block.Inlines?.OfType<Run>().Any(run => run.Text == "A second quartermaster waits.") == true),
                    "the original rendered second paragraph is visible before opening Find");
                Require(!body.GetVisualDescendants().Any(child => child is Image || child.GetType().Name == "InlineLinkButton"),
                    "rendered Markdown attachment never loads local images or activates external links");
                Click(preview, toggle);
                Require(source.IsEffectivelyVisible && source.Text == markdown && !body.IsEffectivelyVisible,
                    "actual source toggle displays only the owned snapshot without editing");
                Click(preview, toggle);
                Require(body.IsEffectivelyVisible && toggle.Focus(), "rendered preview returns focus to the panel header");
                var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                Press(Key.F, PhysicalKey.F, "f", modifier);
                Require(find.IsEffectivelyVisible && find.IsFocused, "primary+F from the real header focuses the file-local search");
                preview.KeyTextInput("quartermaster");
                Pump(120);
                Require(count.Text == "1/2" && body.FindQuery == "quartermaster",
                    "rendered Find spans bold/plain runs and counts the second paragraph");
                Press(Key.Enter, PhysicalKey.Enter, null, RawInputModifiers.None);
                var highlighted = body.GetVisualDescendants().OfType<FindTextBlock>().Where(block => MatchCount(block) > 0).ToArray();
                Require(count.Text == "2/2" && body.FindQuery == "quartermaster" && highlighted.Length == 2 &&
                    highlighted.Any(block => block.Inlines?.OfType<Run>().Any(run => run.Text?.Contains(
                        "A second quartermaster waits.", StringComparison.Ordinal) == true) == true),
                    "Enter advances within the actual attachment and the second rendered paragraph contains a drawn match");
                Press(Key.Escape, PhysicalKey.Escape, null, RawInputModifiers.None);
                Require(!find.IsEffectivelyVisible && string.IsNullOrEmpty(body.FindQuery) &&
                    body.GetVisualDescendants().OfType<FindTextBlock>().All(block => MatchCount(block) == 0) &&
                    preview.IsVisible && !vm.IsThreadFindOpen,
                    "Escape clears scoped highlights and leaves the preview and conversation intact");

                static int MatchCount(FindTextBlock block) =>
                    ((Array)typeof(FindTextBlock).GetMethod("FindSpans", System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic)!.Invoke(block, null)!).Length;

                T Named<T>(string name) where T : Control => preview.GetVisualDescendants().OfType<T>()
                    .Single(control => control.Name == name);
                void Press(Key key, PhysicalKey physical, string? text, RawInputModifiers flags)
                {
                    preview.KeyPress(key, flags, physical, text);
                    preview.KeyRelease(key, flags, physical, text);
                    Pump(120);
                }
            }
            finally
            {
                foreach (var child in owner.OwnedWindows.ToArray()) child.Close();
                owner.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic)!.Invoke(vm, null);
            }
        }
        finally { temp.Delete(recursive: true); }
    }
}
