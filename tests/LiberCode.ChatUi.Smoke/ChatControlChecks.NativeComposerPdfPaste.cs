using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen composerAttachmentFiles.test.ts:49, mounted using actual native clipboard routing.
    internal static void NativeComposerPdfPaste()
    {
        const string before = "LoldR";
        const string pdfName = "report.pdf";
        var bytes = "%PDF-1.4"u8.ToArray();
        var root = Directory.CreateTempSubdirectory("native-composer-pdf-paste-");
        try
        {
            var pdf = Path.Combine(root.FullName, pdfName);
            File.WriteAllBytes(pdf, bytes);
            var notes = Path.Combine(root.FullName, "notes.txt");
            File.WriteAllText(notes, "ordinary non-PDF fixture");
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:fixture", root.CreateSubdirectory("project").FullName);
            var other = store.CreateThread("fixture", "Fixture", "Unrelated draft", Selection);
            store.WriteComposerDraft(other.ThreadId, "Do not change.");
            // The persistent attachment path only snapshots into real owners
            // known to the mounted desktop VM, as it would from the sidebar.
            var pasteOwners = new[]
            {
                "plain-text shortcut with no text",
                "plain-text shortcut with ordinary non-PDF",
                "plain-text shortcut with mixed files",
                "CRLF-only text",
                "explicit paste-as-text",
                "normal matching filename",
                "file-only clipboard",
                "ordinary text-only shift paste",
                "Word-like shift paste",
                "image-only shift paste",
                "Word-like context menu paste",
            }.ToDictionary(label => label, label =>
            {
                var owner = store.CreateThread("fixture", "Fixture", label, Selection);
                store.WriteComposerDraft(owner.ThreadId, before);
                return owner;
            }, StringComparer.Ordinal);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh",
                BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm.Settings, null);
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 900, Height = 550, Content = composer };
            window.Show();
            try
            {
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Headless clipboard unavailable.");
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                Paste("plain-text shortcut with no text", null, asText: true, before, attach: false);
                Console.WriteLine("W1136 no-text explicit clipboard compatibility control passed.");
                Paste("CRLF-only text", "\r\n", asText: false, "L\nR", attach: false);
                Paste("explicit paste-as-text", pdfName, asText: true, "Lreport.pdfR", attach: false);
                Paste("normal matching filename", pdfName, asText: false, before, attach: true);
                Paste("file-only clipboard", null, asText: false, before, attach: true);

                ShiftPasteLiteral("ordinary text-only shift paste", "first\r\nsecond\rthird", "Lfirst\nsecond\nthirdR");
                Paste("plain-text shortcut with ordinary non-PDF", "notes.txt", asText: true, "Lnotes.txtR", attach: false, nonPdfOnly: true);
                Paste("plain-text shortcut with mixed files", pdfName, asText: true, "Lreport.pdfR", attach: false, mixed: true);
                ShiftPasteLiteral("Word-like shift paste", "see original\r\nwords", "Lsee original\nwordsR", rich: true);
                ShiftPasteLiteral("image-only shift paste", null, before, rich: true);
                ShiftPasteLiteral("Word-like context menu paste", "see original\r\nwords", "Lsee original\nwordsR",
                    rich: true, contextMenu: true);
                Require(store.ReadComposerDraft(other.ThreadId) == "Do not change." &&
                    store.ReadComposerQueue().Count == 0 && store.ListThreads().All(thread => thread.Turns.Count == 0),
                    "clipboard routing neither changes another draft nor sends or queues any turn");

                void ShiftPasteLiteral(string label, string? text, string expected, bool rich = false, bool contextMenu = false)
                {
                    var active = vm.Threads.Single(thread => thread.ThreadId == pasteOwners[label].ThreadId);
                    vm.ActiveThread = active;
                    Pump(150);
                    Require(editor.Focus() && editor.IsFocused && editor.Text == before && vm.Attachments.Count == 0,
                        "the real native composer owns the exact initial selected draft for " + label);
                    editor.SelectionStart = 1;
                    editor.SelectionEnd = 4;
                    var formats = new DataTransfer();
                    var htmlFormat = DataFormat.CreateStringPlatformFormat(OperatingSystem.IsMacOS() ? "public.html" :
                        OperatingSystem.IsWindows() ? "HTML Format" : "text/html");
                    const string html = "<p>see <a href='https://example.invalid/inert'>original</a><br>words</p>";
                    if (text is not null)
                    {
                        var item = new DataTransferItem();
                        item.SetText(text);
                        if (rich) item.Set(htmlFormat, html);
                        formats.Add(item);
                    }
                    if (rich)
                    {
                        using var pixels = new SKBitmap(5, 4);
                        pixels.Erase(SKColors.Navy);
                        using var png = pixels.Encode(SKEncodedImageFormat.Png, 100);
                        var pngBytes = png.ToArray();
                        formats.Add(DataTransferItem.Create(DataFormat.Bitmap, () =>
                        {
                            using var stream = new MemoryStream(pngBytes, writable: false);
                            return new Bitmap(stream);
                        }));
                    }
                    clipboard.SetDataAsync(formats).GetAwaiter().GetResult();
                    Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == text,
                        "the isolated native clipboard advertises exactly the independently supplied text flavor or none");
                    if (rich)
                    {
                        using var announced = clipboard.TryGetDataAsync().GetAwaiter().GetResult();
                        Require(announced is not null && announced.Formats.Contains(DataFormat.Bitmap) &&
                            (text is null || announced.TryGetValueAsync(htmlFormat).GetAwaiter().GetResult() == html),
                            "the actual clipboard also exposes the independent synthetic image and, where supplied, Word-like HTML flavors");
                    }
                    Require(editor.IsFocused && editor.SelectionStart == 1 && editor.SelectionEnd == 4 &&
                        vm.ActiveThread?.ThreadId == active.ThreadId && !vm.IsAttachmentImporting,
                        "the real composer still owns the same exact selected range before the physical shortcut");
                    if (contextMenu) ClickPasteAsText();
                    else
                    {
                        var shiftPaste = ClipboardModifier(Key.V) | RawInputModifiers.Shift;
                        window.KeyPress(Key.V, shiftPaste, PhysicalKey.V, null);
                        window.KeyRelease(Key.V, shiftPaste, PhysicalKey.V, null);
                    }
                    Pump(400);
                    for (var i = 0; i < 60 && vm.IsAttachmentImporting; ++i) Pump(50);
                    Require(editor.Text == expected && vm.ComposerText == expected && vm.Attachments.Count == 0 &&
                        !vm.IsAttachmentImporting && vm.ActiveThread?.ThreadId == active.ThreadId,
                        $"native composer plain paste red: {label} uses literal normalized text only and never attaches, actual: " +
                        System.Text.Json.JsonSerializer.Serialize(editor.Text));
                    if (text is null)
                        Require(editor.SelectionStart == 1 && editor.SelectionEnd == 4,
                            "an image-only plain-text clipboard does not replace the existing text or selection");
                    var elapsed = System.Diagnostics.Stopwatch.StartNew();
                    while (elapsed.Elapsed < TimeSpan.FromSeconds(5) && store.ReadComposerDraft(active.ThreadId) != expected)
                    {
                        using var slice = new CancellationTokenSource(TimeSpan.FromMilliseconds(35));
                        Avalonia.Threading.Dispatcher.UIThread.MainLoop(slice.Token);
                        Pump(10);
                    }
                    using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(root.FullName, "fixture.db"));
                    var saved = reopened.ReadFullComposerDraftState(active.ThreadId)!.Value;
                    Require(saved.Body == expected && saved.ReplyTurnId is null && saved.Attachments.Count == 0,
                        "the exact draft persists normalized plain text only, without bitmap, HTML, or file attachment");
                }

                void ClickPasteAsText()
                {
                    var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
                    var character = presenter.TextLayout.HitTestTextPosition(2);
                    var at = presenter.TranslatePoint(character.Center, window);
                    Require(character.Height > 0 && at is { } editorHit && window.InputHitTest(editorHit) is Visual visual &&
                        (ReferenceEquals(visual, editor) || editor.IsVisualAncestorOf(visual)),
                        "the real right-click point hits the existing editor within the selected authored text");
                    window.MouseMove(at!.Value);
                    window.MouseDown(at.Value, MouseButton.Right);
                    window.MouseUp(at.Value, MouseButton.Right);
                    WaitFor(() => editor.ContextMenu is { IsOpen: true }, "a physical click opens the actual MessageInput context menu");
                    var menu = editor.ContextMenu!;
                    Require(menu.Items.OfType<MenuItem>().Any(item => item.Header is "粘贴" or "Paste" && item.IsEffectivelyEnabled) &&
                        editor.SelectionStart == 1 && editor.SelectionEnd == 4,
                        "the native menu already offers enabled ordinary Paste without losing the exact editor selection");
                    var action = menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "PasteAsPlainText");
                    Require(action is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Header: "粘贴为纯文本" or "Paste as Plain Text" },
                        "native composer paste as text menu red: the real editor context menu offers the new explicit plain-text action");
                    var top = TopLevel.GetTopLevel(action!) ?? throw new InvalidOperationException("The paste action has no actual popup host.");
                    Point? itemPoint = null;
                    WaitFor(() =>
                    {
                        foreach (var x in new[] { .5, .25, .75 })
                        foreach (var y in new[] { .5, .25, .75 })
                        {
                            if (action!.TranslatePoint(new Point(action.Bounds.Width * x, action.Bounds.Height * y), top) is { } p &&
                                top.InputHitTest(p) is Visual hit && (ReferenceEquals(hit, action) || action.IsVisualAncestorOf(hit)))
                            {
                                itemPoint = p;
                                return true;
                            }
                        }
                        return false;
                    }, "the real popup item's interior owns the physical left click for Paste as Plain Text");
                    top.MouseMove(itemPoint!.Value);
                    top.MouseDown(itemPoint.Value, MouseButton.Left);
                    top.MouseUp(itemPoint.Value, MouseButton.Left);
                    WaitFor(() => !menu.IsOpen, "the actual Paste as Plain Text menu action dismisses the flyout");
                }

                void Paste(string label, string? text, bool asText, string expected, bool attach, bool nonPdfOnly = false, bool mixed = false)
                {
                    var owner = vm.Threads.Single(thread => thread.ThreadId == pasteOwners[label].ThreadId);
                    vm.ActiveThread = owner;
                    Pump(150);
                    Require(editor.Focus() && editor.IsFocused && editor.Text == before && vm.Attachments.Count == 0,
                        "preflight: owned native input with exact literal and empty tray: " + label);
                    editor.SelectionStart = 1;
                    editor.SelectionEnd = 4;
                    var data = new DataTransfer();
                    AddFile(nonPdfOnly ? notes : pdf);
                    if (mixed) AddFile(notes);
                    void AddFile(string path)
                    {
                        var file = window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)).GetAwaiter().GetResult()
                            ?? throw new InvalidOperationException("Cannot open mounted local clipboard fixture.");
                        data.Add(DataTransferItem.CreateFile(file));
                    }
                    if (text is not null)
                    {
                        var literal = new DataTransferItem();
                        literal.SetText(text);
                        data.Add(literal);
                    }
                    clipboard.SetDataAsync(data).GetAwaiter().GetResult();
                    // Verify literal text before dispatch, without consuming the storage item.
                    if (text is not null)
                        Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == text,
                            "preflight: native clipboard advertises the exact literal: " + label);
                    Require(editor.IsFocused && editor.SelectionStart == 1 && editor.SelectionEnd == 4,
                        "preflight: native editor still owns exact UTF-16 selection: " + label);
                    Console.WriteLine("W1136 native PDF paste preflight: " + label);
                    var modifier = ClipboardModifier(Key.V) | (asText ? RawInputModifiers.Shift : RawInputModifiers.None);
                    window.KeyPress(Key.V, modifier, PhysicalKey.V, null);
                    window.KeyRelease(Key.V, modifier, PhysicalKey.V, null);
                    Pump(400);
                    for (var attempt = 0; attempt < 60 && vm.IsAttachmentImporting; attempt++) Pump(50);
                    var expectedCount = attach ? 1 : 0;
                    Require(!vm.IsAttachmentImporting && vm.ActiveThread?.ThreadId == owner.ThreadId &&
                        editor.Text == expected && vm.ComposerText == expected && vm.Attachments.Count == expectedCount,
                        $"W1136 PDF paste routing ({label}): expected {expected.Replace("\n", "\\n", StringComparison.Ordinal)} / {expectedCount}; actual {editor.Text?.Replace("\n", "\\n", StringComparison.Ordinal)} / {vm.Attachments.Count}");

                    if (attach)
                        Require(vm.Attachments.Single() is { Name: pdfName, IsImage: false },
                            "ordinary PDF is still the original named non-image attachment");
                    // Pump drives render jobs, but not the production autosave timer.
                    var elapsed = System.Diagnostics.Stopwatch.StartNew();
                    while (elapsed.Elapsed < TimeSpan.FromSeconds(5) &&
                        !(store.ReadFullComposerDraftState(owner.ThreadId) is { } draft &&
                          draft.Body == expected && draft.Attachments.Count == expectedCount))
                    {
                        using var slice = new CancellationTokenSource(TimeSpan.FromMilliseconds(35));
                        Avalonia.Threading.Dispatcher.UIThread.MainLoop(slice.Token);
                        Pump(10);
                    }
                    using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(root.FullName, "fixture.db"));
                    var saved = reopened.ReadFullComposerDraftState(owner.ThreadId)!.Value;
                    Require(saved.Body == expected && saved.Attachments.Count == expectedCount,
                        "only the expected content persists on the exact draft owner: " + label +
                        "; recorded: " + System.Text.Json.JsonSerializer.Serialize(saved.Body) +
                        "; count: " + saved.Attachments.Count + "; " + vm.AttachmentFeedback);
                    if (attach)
                    {
                        Require(saved.Attachments.Single().Name == pdfName &&
                            File.ReadAllBytes(store.QueuedFiles.PathFor(saved.Attachments.Single())).SequenceEqual(bytes),
                            "ordinary PDF keeps exact original bytes, filename and non-image attachment type: " + label);
                    }
                }
                Console.WriteLine("W1136 mounted native PDF paste and SQLite owner proof passed.");
            }
            finally { window.Close(); }
        }
        finally { root.Delete(recursive: true); }
    }
}
