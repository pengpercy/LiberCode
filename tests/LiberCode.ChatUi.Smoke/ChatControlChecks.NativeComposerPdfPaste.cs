using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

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
                Paste("plain-text shortcut with ordinary non-PDF", "notes.txt", asText: true, before, attach: false, nonPdfOnly: true);
                Paste("plain-text shortcut with mixed files", pdfName, asText: true, before, attach: false, mixed: true);
                Console.WriteLine("W1136 explicit unsupported clipboard compatibility controls passed.");
                Paste("CRLF-only text", "\r\n", asText: false, "L\nR", attach: false);
                Paste("explicit paste-as-text", pdfName, asText: true, "Lreport.pdfR", attach: false);
                Paste("normal matching filename", pdfName, asText: false, before, attach: true);
                Paste("file-only clipboard", null, asText: false, before, attach: true);

                Require(store.ReadComposerDraft(other.ThreadId) == "Do not change." &&
                    store.ReadComposerQueue().Count == 0 && store.ListThreads().All(thread => thread.Turns.Count == 0),
                    "clipboard routing neither changes another draft nor sends or queues any turn");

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
