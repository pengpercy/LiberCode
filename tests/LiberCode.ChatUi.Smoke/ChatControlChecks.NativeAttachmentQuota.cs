using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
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
    // Frozen composerDraftStore.test.ts:371. The remaining slot belongs to
    // the first selected file, not the next image or a separate file quota.
    internal static void NativeAttachmentQuota()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string prompt = "Keep this local draft.";
        var root = Directory.CreateTempSubdirectory("native-attachment-quota-");
        try
        {
            var database = Path.Combine(root.FullName, "quota.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:fixture", root.CreateSubdirectory("project").FullName);
            var thread = store.CreateThread("fixture", "Fixture", "Combined quota", Selection);
            var other = store.CreateThread("fixture", "Fixture", "Independent draft", Selection);
            store.WriteComposerDraft(thread.ThreadId, prompt);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 980, Height = 720, Content = composer };
            try
            {
                window.Show();
                Pump(180);
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                var feedback = composer.FindControl<TextBlock>("AttachmentFeedbackLabel")!;
                var card = composer.FindControl<Border>("InputCard")!;
                Require(vm.Providers.Count == 0 && card.IsEffectivelyVisible, "only the offline native Composer receives drops");
                var imports = 0;
                vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.IsAttachmentImporting) && vm.IsAttachmentImporting) imports++; };
                Require(ComposerAttachment.MaxCount == 100 && editor.Text == prompt && vm.Attachments.Count == 0,
                    "the frozen 100-slot quota starts with an empty tray and authored prompt");
                var images = Enumerable.Range(0, 99).Select(i => LocalFile($"image-{i}.png", Png((byte)i))).ToArray();
                DropFiles(images);
                var first = vm.Attachments.ToArray();
                Require(first.Length == 99 && first.All(file => file.IsImage && file.Preview is not null) &&
                    first.Select(file => file.Name).SequenceEqual(Enumerable.Range(0, 99).Select(i => $"image-{i}.png")) &&
                    composer.GetVisualDescendants().OfType<Button>().Count(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("attachmentClose")) == 99,
                    $"the first selection keeps all 99 decoded images in order, saw {first.Length}");
                DropFiles([LocalFile("report.pdf", "report"u8.ToArray()), LocalFile("other.pdf", "overflow"u8.ToArray())]);
                var full = vm.Attachments.ToArray();
                Require(imports == 2 && full.Length == 100 && full.Take(99).SequenceEqual(first) &&
                    full[^1] is { Name: "report.pdf", IsImage: false } && AtLimit() &&
                    composer.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                        label.IsEffectivelyVisible && label.Text == "report.pdf"),
                    "only the first ordinary file takes the last slot and the rejected second file is announced");

                var guard = store.ReadComposerDraftWriteGuard(thread.ThreadId);
                var snapshots = store.ReadFullComposerDraftState(thread.ThreadId)!.Value.Attachments;
                var directory = Path.GetDirectoryName(store.QueuedFiles.PathFor(snapshots[0]))!;
                var before = Directory.GetFiles(directory).Order().ToArray();
                Require(before.Length == 100 && snapshots.Select(file => file.Name).SequenceEqual(full.Select(file => file.Name)),
                    "the two drops persisted the exact combined tray, no second file");
                PasteBitmap(240);
                var after = Directory.GetFiles(directory).Order().ToArray();
                Require(imports == 3 && AtLimit() && editor.Text == prompt && vm.Attachments.SequenceEqual(full) &&
                    store.ReadComposerDraftWriteGuard(thread.ThreadId) == guard,
                    "the rejected bitmap preserves all 100 identities, the text and the stored draft");
                using (var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database))
                {
                    var saved = reopened.ReadFullComposerDraftState(thread.ThreadId)!.Value;
                    Require(saved.Body == prompt && saved.Attachments.SequenceEqual(snapshots) &&
                        saved.Attachments.All(file => Convert.ToHexString(SHA256.HashData(
                            File.ReadAllBytes(reopened.QueuedFiles.PathFor(file)))) == file.Hash) &&
                        reopened.ReadComposerDraft(other.ThreadId) is null && reopened.ReadComposerQueue().Count == 0 &&
                        reopened.ListThreads().All(item => item.Turns.Count == 0),
                        "reopening SQLite preserves ordered names and byte-verified snapshots without a send or queue");
                }
                Require(after.SequenceEqual(before),
                    $"W885 rejected clipboard bitmap must not create a durable snapshot: before={before.Length}, after={after.Length}");

                PasteBitmap(241, leaveFullDraft: true);
                Require(vm.ActiveThread?.ThreadId == other.ThreadId && vm.Attachments.Count == 0 &&
                    !feedback.IsEffectivelyVisible && before.SequenceEqual(Directory.GetFiles(directory).Order()) &&
                    store.ReadComposerDraftWriteGuard(thread.ThreadId) == guard,
                    "delayed clipboard data checks the original full draft without writing or warning in the other one");
                PasteBitmap(242);
                Require(vm.Attachments.Single().IsImage && !feedback.IsEffectivelyVisible &&
                    store.ReadFullComposerDraftState(other.ThreadId)?.Attachments.Count == 1 &&
                    store.ReadComposerDraftWriteGuard(thread.ThreadId) == guard &&
                    store.ListThreads().All(item => item.Turns.Count == 0) && store.ReadComposerQueue().Count == 0,
                    "a normal bitmap paste still saves in the other draft without touching the full one");

                bool AtLimit() => feedback.IsEffectivelyVisible && feedback.Text == vm.AttachmentFeedback &&
                    feedback.Text is "每条消息最多添加 100 个附件。" or "Add up to 100 attachments per message.";

                IStorageFile LocalFile(string name, byte[] bytes)
                {
                    var path = Path.Combine(root.FullName, name);
                    File.WriteAllBytes(path, bytes);
                    return window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)).GetAwaiter().GetResult()
                        ?? throw new InvalidOperationException("Cannot open the disposable fixture file.");
                }

                void DropFiles(IReadOnlyList<IStorageFile> files)
                {
                    var transfer = new DataTransfer();
                    foreach (var file in files) transfer.Add(DataTransferItem.CreateFile(file));
                    var over = Dispatch(DragDrop.DragOverEvent);
                    var drop = Dispatch(DragDrop.DropEvent);
                    Require(over.Handled && over.DragEffects == DragDropEffects.Copy && drop.Handled,
                        "the mounted input card accepts the native file transfer");
                    FinishImport();

                    DragEventArgs Dispatch(RoutedEvent<DragEventArgs> routed)
                    {
                        var factory = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                            .Single(item => item.GetParameters().Any(parameter => parameter.ParameterType == typeof(IDataTransfer)));
                        var parameters = factory.GetParameters().Select<ParameterInfo, object>(parameter => parameter.ParameterType switch
                        {
                            var type when type.IsInstanceOfType(routed) => routed,
                            var type when type.IsInstanceOfType(transfer) => transfer,
                            var type when type == typeof(Point) => new Point(100, 50),
                            var type when type == typeof(KeyModifiers) => KeyModifiers.None,
                            var type when type == typeof(DragDropEffects) => DragDropEffects.Copy,
                            var type when type.IsInstanceOfType(card) => card,
                            _ => throw new InvalidOperationException("Unexpected installed Avalonia drag event signature.")
                        }).ToArray();
                        var delivery = (DragEventArgs)factory.Invoke(parameters);
                        delivery.DragEffects = DragDropEffects.Copy;
                        card.RaiseEvent(delivery);
                        return delivery;
                    }
                }

                void PasteBitmap(byte color, bool leaveFullDraft = false)
                {
                    var data = new QuotaBitmapClipboard();
                    window.Clipboard!.SetDataAsync(data).GetAwaiter().GetResult();
                    Require(editor.Focus(), "the mounted editor accepts the paste shortcut");
                    var modifier = ClipboardModifier(Key.V);
                    window.KeyPress(Key.V, modifier, PhysicalKey.V, null);
                    window.KeyRelease(Key.V, modifier, PhysicalKey.V, null);
                    WaitFor(() => data.Requested && vm.IsAttachmentImporting, "the editor requests the synthetic bitmap");
                    if (leaveFullDraft)
                    {
                        vm.SelectThreadCommand.Execute(other);
                        WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId, "switch before bitmap delivery");
                    }
                    using var bytes = new MemoryStream(Png(color));
                    data.Content.SetResult(new Bitmap(bytes));
                    FinishImport();
                }

                void FinishImport()
                {
                    var clock = Stopwatch.StartNew();
                    while (vm.IsAttachmentImporting && clock.Elapsed < TimeSpan.FromSeconds(35)) Pump(15);
                    Pump(100);
                    Require(!vm.IsAttachmentImporting, $"attachment import did not finish, tray={vm.Attachments.Count}");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }

        static byte[] Png(byte color)
        {
            using var pixels = new SKBitmap(4, 3);
            pixels.Erase(new SKColor(color, 75, 130));
            using var png = pixels.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }
    }

    private sealed class QuotaBitmapClipboard : IAsyncDataTransfer, IAsyncDataTransferItem
    {
        public IReadOnlyList<DataFormat> Formats => [DataFormat.Bitmap];
        public IReadOnlyList<IAsyncDataTransferItem> Items => [this];
        public bool Requested { get; private set; }
        public TaskCompletionSource<object?> Content { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<object?> TryGetRawAsync(DataFormat format)
        {
            if (format != DataFormat.Bitmap) return Task.FromResult<object?>(null);
            Requested = true;
            return Content.Task;
        }
        public void Dispose() { }
    }
}
