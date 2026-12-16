using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeReviewedTranscriptAttachment()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string sourceTitle = "Reviewed source";
        const string targetTitle = "Ordinary target draft";
        const string draft = "Keep this unsent text and do not dispatch.";
        const string user = "A reviewed question with 中文.";
        const string reply = "A reviewed answer.\nSecond line.";
        const string update = "A new answer in a later source version.";
        var fixture = Directory.CreateTempSubdirectory("libercode-reviewed-transcript-native-");
        try
        {
            var root = fixture.CreateSubdirectory("checkout").FullName;
            var path = Path.Combine(fixture.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:review-source", root);
            var source = store.CreateThread("review-source", "Fixture", sourceTitle, Selection);
            var target = store.CreateThread("review-source", "Fixture", targetTitle, Selection);
            store.AppendTurn(source.ThreadId, user, reply, Selection);
            store.WriteComposerDraft(target.ThreadId, draft);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(target.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1250, Height = 820, DataContext = vm };
            window.Show();
            try
            {
                WaitFor(() => vm.ComposerText == draft && Row() is not null, "real sidebar source and ordinary active draft mounted");
                var before = peer.ReadComposerDraftWriteGuard(target.ThreadId);
                var cancel = Review();
                var originalText = Preview(cancel);
                var originalName = NameOf(cancel);
                VerifyText(originalText, 3);
                Require(originalName.StartsWith(sourceTitle + "-", StringComparison.Ordinal) &&
                    originalName.EndsWith(".jsonl", StringComparison.Ordinal), "dialog shows a source-versioned JSONL filename");
                var cancelButton = ControlNamed<Button>(cancel, "CancelReviewedTranscript");
                Require(cancelButton.IsDefault && !ControlNamed<Button>(cancel, "ConfirmReviewedTranscript").IsDefault,
                    "cancel rather than attach is the explicit default action");
                WaitFor(() => cancelButton.IsFocused, "the original modal focus is on cancel");
                cancel.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                if (cancel.IsVisible)
                    cancel.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                WaitFor(() => !cancel.IsVisible, "native Enter uses default cancel, not attachment approval");
                Require(peer.ReadComposerDraftWriteGuard(target.ThreadId) == before && vm.Attachments.Count == 0 &&
                    vm.ActiveThread?.ThreadId == target.ThreadId, "default cancel leaves the exact target draft and attachment set unchanged");

                // Race before the first attachment so no duplicate check can explain refusal.
                var stale = Review();
                Require(NameOf(stale) == originalName && Preview(stale) == originalText,
                    "reviewing the same snapshot gives identical bytes and stable filename");
                peer.AppendTurn(source.ThreadId, "A later reviewed question.", update, Selection);
                ClickExact(stale, ControlNamed<Button>(stale, "ConfirmReviewedTranscript"));
                WaitFor(() => ControlNamed<TextBlock>(stale, "ReviewedTranscriptStatus").Text is { Length: > 0 },
                    "confirmation of obsolete reviewed bytes refuses in the still-mounted dialog");
                Require(peer.ReadComposerDraftWriteGuard(target.ThreadId) == before && vm.Attachments.Count == 0,
                    "stale confirmation cannot append an attachment to the previously unchanged draft");
                ClickExact(stale, ControlNamed<Button>(stale, "CancelReviewedTranscript"));
                WaitFor(() => !stale.IsVisible, "dismiss stale review");
                var latest = Review();
                var latestText = Preview(latest);
                var latestName = NameOf(latest);
                VerifyText(latestText, 5);
                Require(latestName != originalName && ParseLine(latestText, 4, "text") == update,
                    "new authoritative source version changes the reviewed filename and shows the new answer");
                ClickExact(latest, ControlNamed<Button>(latest, "ConfirmReviewedTranscript"));
                WaitFor(() => !latest.IsVisible && vm.Attachments.Count == 1 &&
                    peer.ReadFullComposerDraftState(target.ThreadId)?.Attachments.Count == 1,
                    "explicit native confirmation attaches to the current ordinary draft exactly once");
                var saved = peer.ReadFullComposerDraftState(target.ThreadId)!.Value;
                var descriptor = saved.Attachments.Single();
                var approvedBytes = Encoding.UTF8.GetBytes(latestText);
                Require(saved.Body == draft && vm.ComposerText == draft && descriptor.Name == latestName &&
                    descriptor.SizeBytes == approvedBytes.Length && descriptor.Hash == Convert.ToHexString(SHA256.HashData(approvedBytes)) &&
                    File.ReadAllBytes(store.QueuedFiles.PathFor(descriptor)).SequenceEqual(approvedBytes),
                    "durable attachment descriptor and bytes equal the exact read-only approved text");
                Require(vm.ActiveThread?.ThreadId == target.ThreadId &&
                    peer.ListThreads().Count == 2 && peer.GetThread(target.ThreadId)!.Turns.Count == 0 &&
                    peer.GetThread(source.ThreadId)!.Turns.Count == 2 && peer.ReadComposerQueue().Count == 0 &&
                    peer.ReadFullComposerDraftState(source.ThreadId) is null &&
                    peer.ReadFullComposerDraftState(target.ThreadId)?.Attachments.SequenceEqual([descriptor]) == true,
                    "review never sends, switches conversation, stages any source draft or changes existing attachments without consent");
                Console.WriteLine("Native reviewed transcript: default cancel, exact approved bytes, stable versioned name, stale refusal, no send.");

                Button? Row() => window.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == source.ThreadId);
                Window Review()
                {
                    var sourceButton = Row() ?? throw new InvalidOperationException("The actual source sidebar row must be visible.");
                    sourceButton.BringIntoView();
                    WaitFor(() => Hit(window, sourceButton), "source right-click targets the exact real sidebar row");
                    var point = Center(sourceButton, window);
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Right);
                    window.MouseUp(point, MouseButton.Right);
                    ContextMenu? Menu() => window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>()
                        .SingleOrDefault(menu => menu.IsOpen);
                    WaitFor(() => Menu() is not null, "the actual source sidebar context menu opened");
                    var item = Menu()!.Items.OfType<MenuItem>().SingleOrDefault(candidate => candidate.Name == "AttachReviewedTranscript") ??
                        throw new InvalidOperationException("W1032 red: actual mounted source menu lacks the reviewed transcript attachment action.");
                    Require(item.IsEffectivelyEnabled && item.Focus(), "ordinary draft can review this completed peer conversation");
                    var host = TopLevel.GetTopLevel(item)!;
                    host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                    host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                    Window? Dialog() => window.OwnedWindows.SingleOrDefault(d => d.IsVisible && d.Name == "ReviewedTranscriptDialog");
                    WaitFor(() => Dialog() is not null, "real sidebar action shows its owned read-only approval dialog");
                    var dialog = Dialog()!;
                    Require(ControlNamed<TextBlock>(dialog, "ReviewedTranscriptSource").Text?.EndsWith(sourceTitle, StringComparison.Ordinal) == true &&
                        ControlNamed<TextBlock>(dialog, "ReviewedTranscriptTarget").Text?.EndsWith(targetTitle, StringComparison.Ordinal) == true,
                        "approval displays both exact conversation identities, not the wrong draft");
                    return dialog;
                }
                static string Preview(Window dialog)
                {
                    var text = ControlNamed<TextBox>(dialog, "ReviewedTranscriptText");
                    Require(text.IsReadOnly && text.Text is { Length: > 0 }, "approval payload is a real readable, immutable preview");
                    return text.Text!;
                }
                static string NameOf(Window dialog)
                {
                    var label = ControlNamed<TextBlock>(dialog, "ReviewedTranscriptFileName").Text!;
                    return label[(label.IndexOf(": ", StringComparison.Ordinal) + 2)..];
                }
                void VerifyText(string value, int expectedLines)
                {
                    Require(value.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == expectedLines &&
                        ParseLine(value, 0, "threadId") == source.ThreadId && ParseLine(value, 0, "title") == sourceTitle &&
                        ParseLine(value, 1, "role") == "user" && ParseLine(value, 1, "text") == user &&
                        ParseLine(value, 2, "role") == "assistant" && ParseLine(value, 2, "text") == reply &&
                        !value.Contains(draft, StringComparison.Ordinal),
                        "approved JSONL contains only exact source identity and ordered approved user and assistant text");
                }
                static string? ParseLine(string text, int line, string property)
                {
                    using var json = JsonDocument.Parse(text.Split('\n', StringSplitOptions.RemoveEmptyEntries)[line]);
                    return json.RootElement.GetProperty(property).GetString();
                }
                static T ControlNamed<T>(Window dialog, string name) where T : Control =>
                    dialog.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
                static bool Hit(Window host, Control control) => control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
                    control.Bounds.Width > 0 && control.Bounds.Height > 0 && host.InputHitTest(Center(control, host)) is Visual hit &&
                    (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));
                static void ClickExact(Window host, Button control)
                {
                    WaitFor(() => Hit(host, control), "modal button owns its actual pointer hit: " + control.Name);
                    Click(host, control);
                }
            }
            finally
            {
                foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
