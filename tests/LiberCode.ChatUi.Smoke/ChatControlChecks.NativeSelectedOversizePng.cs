using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSelectedOversizePng()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string prompt = "Keep exact local draft";
        var root = Directory.CreateTempSubdirectory("native-selected-oversize-png-");
        try
        {
            var database = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:fixture", root.CreateSubdirectory("checkout").FullName);
            var thread = store.CreateThread("fixture", "Fixture", "Owned draft", Selection);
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
                var card = composer.FindControl<Border>("InputCard")!;
                var feedback = composer.FindControl<TextBlock>("AttachmentFeedbackLabel")!;
                Require(vm.Providers.Count == 0 && card.IsEffectivelyVisible && editor.Text == prompt &&
                    vm.Attachments.Count == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId,
                    "real mounted ordinary composer owns exact unsent local draft");
                // This process-specific private root belongs only to the
                // isolated fixture. Observe the exact native snapshot files,
                // never inspect or remove another process/user's files.
                var draftRoot = (string)typeof(ComposerAttachment).GetField("DraftRoot",
                    BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
                string[] PrivateFiles() => Directory.Exists(draftRoot) ?
                    Directory.GetFiles(draftRoot).Order(StringComparer.Ordinal).ToArray() : [];
                var privateBaseline = PrivateFiles();
                Require(privateBaseline.Length == 0,
                    "fresh fixture process owns no retained private attachment snapshots");
                var tiny = Png(8, 8);
                var source = Png(2300, 1900);
                Require(source.Length > ComposerAttachment.MaxImageBytes && source.Length <= 18 * 1024 * 1024 &&
                    source.Length < ComposerAttachment.MaxFileBytes,
                    $"actual valid static PNG crosses image limit and remains in the hard 18 MiB fixture budget ({source.Length})");
                using (var bitmap = SKBitmap.Decode(source))
                    Require(bitmap is { Width: 2300, Height: 1900 } && bitmap.GetPixel(0, 0).Alpha == 0,
                        "a real decoder sees exact source geometry and transparent corner");
                var sourcePath = Path.Combine(root.FullName, "large.png");
                var sourceHash = Convert.ToHexString(SHA256.HashData(source));
                File.WriteAllBytes(sourcePath, source);
                var sourceFrameCount = -1;
                using (var stream = new SKManagedStream(new MemoryStream(source, writable: false), true))
                using (var codec = SKCodec.Create(stream))
                {
                    Require(codec is not null && codec.EncodedFormat == SKEncodedImageFormat.Png &&
                        codec.EncodedOrigin == SKEncodedOrigin.TopLeft && codec.FrameCount is >= 0 and <= 1 &&
                        codec.Info.Width == 2300 && codec.Info.Height == 1900,
                        "actual independent source codec observes documented static frame count and exact geometry");
                    sourceFrameCount = codec!.FrameCount;
                }
                var sourceChunks = InspectPngChunks(source);
                Console.WriteLine($"Native selected PNG source diagnostic: frames={sourceFrameCount}; sourceBytes={source.Length}; chunks={sourceChunks}");
                var helperType = typeof(ComposerAttachment).Assembly.GetType("LiberCode.ViewModels.SelectedPngCompression");
                if (helperType is not null)
                {
                    using var checkedSource = File.OpenRead(sourcePath);
                    var acceptedSource = (bool)helperType.GetMethod("IsStaticPng", BindingFlags.Static | BindingFlags.NonPublic)!
                        .Invoke(null, [checkedSource, CancellationToken.None])!;
                    Console.WriteLine($"Native selected PNG source diagnostic: exact production staticGate={acceptedSource}");
                    Require(acceptedSource, "exact generated source passes production static chunk whitelist and CRC, without widening it");
                }
                Drop(PathFor("small.png", tiny));
                var savedSmall = Stored().Attachments.Single();
                Require(vm.Attachments.Single() is { Name: "small.png", MimeType: "image/png", IsImage: true } &&
                    savedSmall.Hash == Convert.ToHexString(SHA256.HashData(tiny)) &&
                    File.ReadAllBytes(store.QueuedFiles.PathFor(savedSmall)).SequenceEqual(tiny) &&
                    PrivateFiles().SequenceEqual(privateBaseline),
                    "under-budget selected PNG retains exact bytes, name and native format");
                var guard = store.ReadComposerDraftWriteGuard(thread.ThreadId);
                Console.WriteLine("Native selected PNG preflight: real oversized static PNG, original transparent geometry, mounted ordinary file drop and exact durable small control.");
                Drop(sourcePath);
                if (vm.Attachments.Count == 1)
                {
                    if (helperType is not null)
                    {
                        // Read-only diagnosis on the same already-permitted
                        // synthetic source, never bypass the production gate.
                        var probe = (byte[]?)helperType.GetMethod("TryEncode", BindingFlags.Static | BindingFlags.Public)!
                            .Invoke(null, [sourcePath, CancellationToken.None]);
                        Console.WriteLine($"Native selected PNG diagnostic retained refusal: helperBytes={probe?.Length.ToString() ?? "null"}; visibleFeedback={vm.AttachmentFeedback}");
                    }
                    Require(feedback.IsEffectivelyVisible &&
                        (feedback.Text is "图片大小不能超过 10 MB。" or "Images must be 10 MB or less.") &&
                        Stored().Attachments.SequenceEqual([savedSmall]) &&
                        store.ReadComposerDraftWriteGuard(thread.ThreadId) == guard &&
                        PrivateFiles().SequenceEqual(privateBaseline) &&
                        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sourcePath))) == sourceHash,
                        "old refusal must be exact image-size feedback, original source and draft unchanged");
                    Console.WriteLine("Native selected PNG old outcome: ordinary drop refuses real oversized static PNG at 10 MiB despite valid source.");
                }
                Require(vm.Attachments.Count == 2,
                    "native selected PNG red: oversized valid static PNG should enter the owned draft as a bounded WebP copy");
                var snapshot = Stored();
                Require(snapshot.Attachments.Count == 2 && snapshot.Attachments[0] == savedSmall,
                    "native durable tray contains original small image plus one derived copy");
                var compressed = vm.Attachments[1];
                var descriptor = snapshot.Attachments[1];
                Require(compressed is { Name: "large.compressed.webp", MimeType: "image/webp", IsImage: true } &&
                    descriptor.Name == compressed.Name && descriptor.MimeType == compressed.MimeType &&
                    descriptor.SizeBytes == compressed.SizeBytes && descriptor.SizeBytes <= ComposerAttachment.MaxImageBytes &&
                    descriptor.SizeBytes < source.Length && descriptor.Hash != sourceHash &&
                    Task.Run(() => store.QueuedFiles.VerifyAsync(descriptor, CancellationToken.None)).GetAwaiter().GetResult() &&
                    compressed.Preview is not null &&
                    PrivateFiles().SequenceEqual(privateBaseline) &&
                    composer.GetVisualDescendants().OfType<Button>().Count(button => button.IsEffectivelyVisible &&
                        button.Classes.Contains("attachmentClose")) == 2,
                    "native tray and durable descriptor agree on the actual compressed WebP snapshot");
                var encoded = File.ReadAllBytes(store.QueuedFiles.PathFor(descriptor));
                var outputFrameCount = -1;
                using (var stream = new SKManagedStream(new MemoryStream(encoded, writable: false), true))
                using (var codec = SKCodec.Create(stream))
                {
                    Require(codec is not null && codec.EncodedFormat == SKEncodedImageFormat.Webp &&
                        codec.EncodedOrigin == SKEncodedOrigin.TopLeft && codec.FrameCount is >= 0 and <= 1 &&
                        codec.Info.Width == 2300 && codec.Info.Height == 1900 &&
                        Convert.ToHexString(SHA256.HashData(encoded)) == descriptor.Hash,
                        "real encoded bytes independently verify exact MIME, static frame count, geometry and immutable fingerprint");
                    outputFrameCount = codec!.FrameCount;
                }
                Require(IsStaticWebP(encoded), "generated WebP RIFF has one image and no animation feature or chunks");
                Console.WriteLine($"Native selected PNG frame diagnostic: source={sourceFrameCount}; output={outputFrameCount}; encodedBytes={encoded.Length}");
                Console.WriteLine("Native selected PNG static frame witness: exact source passed unchanged PNG chunk gate; actual output has documented static frame count and no WebP animation chunks.");
                using (var bitmap = SKBitmap.Decode(encoded))
                    Require(bitmap is { Width: 2300, Height: 1900 } &&
                        bitmap.GetPixel(0, 0).Alpha == 0 && bitmap.GetPixel(500, 500).Alpha == 255,
                        "native WebP preserves transparent and opaque regions");
                Require(snapshot.Body == prompt && editor.Text == prompt &&
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sourcePath))) == sourceHash,
                    "conversion does not modify the original selected file or authored text");
                Console.WriteLine("Native selected PNG vector: actual WebP bytes, original geometry and alpha, matching queue hash, unchanged selected file.");

                var stableGuard = store.ReadComposerDraftWriteGuard(thread.ThreadId);
                var stablePaths = Directory.GetFiles(Path.GetDirectoryName(store.QueuedFiles.PathFor(descriptor))!).Order().ToArray();
                void Unchanged() => Require(Stored().Attachments.SequenceEqual(snapshot.Attachments) &&
                    store.ReadComposerDraftWriteGuard(thread.ThreadId) == stableGuard &&
                    Directory.GetFiles(Path.GetDirectoryName(store.QueuedFiles.PathFor(descriptor))!).Order().SequenceEqual(stablePaths) &&
                    vm.Attachments.Count == 2 && vm.ComposerText == prompt && editor.Text == prompt &&
                    PrivateFiles().SequenceEqual(privateBaseline),
                    "refusal/cancellation leaves exact existing draft, tray, durable objects and private-file baseline unchanged");
                // The old byte-preserving ReadAsync path remains strict for
                // annotation and package validation (no import opt-in).
                using (var plain = new MemoryStream(source, writable: false))
                {
                    var refused = false;
                    try { _ = Task.Run(() => ComposerAttachment.ReadAsync("large.png", plain)).GetAwaiter().GetResult(); }
                    catch (InvalidDataException ex) when (ex.Message == "image-size") { refused = true; }
                    Require(refused, "default image read retains exact old byte-preserving admission");
                    Unchanged();
                }
                // Each adversarial source is independently retired after its
                // actual drop and unchanged-owner assertion. Preserve the main
                // source until the end; do not accumulate 10+ MiB fixture copies.
                void DropRejected(string name, byte[] bytes)
                {
                    var path = PathFor(name, bytes);
                    try { Drop(path); Unchanged(); }
                    finally { File.Delete(path); }
                    Require(!File.Exists(path), "only this completed synthetic refusal source was cleaned");
                }
                var crcBad = (byte[])source.Clone();
                crcBad[^1] ^= 1;
                DropRejected("crc.png", crcBad);
                var trailing = source.Concat(new byte[] { 1 }).ToArray();
                DropRejected("trailing.png", trailing);
                var animation = InsertChunk(source, "acTL"u8, new byte[] { 0, 0, 0, 1, 0, 0, 0, 0 });
                DropRejected("animation-marked.png", animation);
                var orientation = InsertChunk(source, "eXIf"u8, new byte[] { 0x49, 0x49, 42, 0, 8, 0, 0, 0, 0, 0 });
                DropRejected("orientation-marked.png", orientation);
                var compressedMetadata = InsertChunk(source, "iCCP"u8, new byte[] { 65, 0, 0, 120, 1 });
                DropRejected("profile-marked.png", compressedMetadata);
                var overGeometry = (byte[])source.Clone();
                BinaryPrimitives.WriteUInt32BigEndian(overGeometry.AsSpan(16, 4), 4097);
                BinaryPrimitives.WriteUInt32BigEndian(overGeometry.AsSpan(29, 4), Crc32(overGeometry.AsSpan(12, 17)));
                DropRejected("geometry.png", overGeometry);
                DropRejected("wrong.jpg", source);
                var cancelPath = PathFor("cancel.png", source);
                try
                {
                    Drop(cancelPath, cancel: true); Unchanged();
                    Require(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(cancelPath))) == sourceHash,
                        "cancellation keeps exact source bytes");
                }
                finally { File.Delete(cancelPath); }
                Require(!File.Exists(cancelPath) && File.Exists(sourcePath) &&
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(sourcePath))) == sourceHash &&
                    Directory.GetFiles(root.FullName).Where(path => path.EndsWith(".png", StringComparison.Ordinal) ||
                        path.EndsWith(".jpg", StringComparison.Ordinal)).Order().SequenceEqual(
                            new[] { Path.Combine(root.FullName, "small.png"), sourcePath }.Order()),
                    "all completed synthetic adversarial sources retired; both selected originals retained exactly");
                Console.WriteLine("Native selected PNG cleanup: completed synthetic adversarial files retired individually, original selected source retained unchanged.");
                Require(PrivateFiles().SequenceEqual(privateBaseline), "exact isolated private snapshot baseline restored after all operations");
                Console.WriteLine("Native selected PNG private-copy proof: source capped at 18 MiB, no temporary native snapshot files retained after every completed import/refusal/cancel.");
                using (var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database))
                    Require(reopened.ReadFullComposerDraftState(thread.ThreadId)!.Value.Attachments.SequenceEqual(snapshot.Attachments) &&
                        reopened.ReadComposerDraft(thread.ThreadId) == prompt &&
                        reopened.ReadComposerQueue().Count == 0 && reopened.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                        Task.Run(() => reopened.QueuedFiles.VerifyAsync(descriptor, CancellationToken.None)).GetAwaiter().GetResult(),
                        "independent SQLite reopen owns only the two exact snapshots, with no queue or dispatch");
                Console.WriteLine("Native selected PNG accepted: bounded static conversion, byte-preserving default/small reads, malformed/animation/orientation/compressed-metadata/geometry/type refusals and cancellation, exact durable ownership.");

                (string Body, IReadOnlyList<ComposerQueueAttachment> Attachments) Stored()
                {
                    var state = store.ReadFullComposerDraftState(thread.ThreadId)!.Value;
                    return (state.Body, state.Attachments);
                }
                string PathFor(string name, byte[] bytes)
                {
                    var path = Path.Combine(root.FullName, name);
                    File.WriteAllBytes(path, bytes);
                    return path;
                }
                void Drop(string path, bool cancel = false)
                {
                    var file = window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)).GetAwaiter().GetResult()
                        ?? throw new InvalidOperationException("cannot open private synthetic file");
                    var transfer = new DataTransfer();
                    transfer.Add(DataTransferItem.CreateFile(file));
                    var over = Dispatch(DragDrop.DragOverEvent);
                    var drop = Dispatch(DragDrop.DropEvent);
                    Require(over.Handled && over.DragEffects == DragDropEffects.Copy && drop.Handled,
                        "actual mounted composer receives ordinary selected-file Copy transfer");
                    if (cancel)
                    {
                        Require(vm.IsAttachmentImporting && vm.CanCancelAttachmentImport, "real asynchronous import owns cancellable slot");
                        vm.CancelAttachmentImportCommand.Execute(null);
                    }
                    var watch = Stopwatch.StartNew();
                    while (vm.IsAttachmentImporting && watch.Elapsed < TimeSpan.FromSeconds(60)) Pump(15);
                    Pump(100);
                    Require(!vm.IsAttachmentImporting, "native selected-file import completed");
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
                            _ => throw new InvalidOperationException("unexpected installed drag event signature")
                        }).ToArray();
                        var args = (DragEventArgs)factory.Invoke(parameters);
                        args.DragEffects = DragDropEffects.Copy;
                        card.RaiseEvent(args);
                        return args;
                    }
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }

        static string InspectPngChunks(byte[] bytes)
        {
            var chunks = new List<(string Type, uint Length)>();
            var offset = 8;
            for (var count = 0; count < 65_536 && offset <= bytes.Length - 12; count++)
            {
                var length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, 4));
                Require(length <= bytes.Length - offset - 12, "synthetic source has bounded complete PNG chunks");
                var size = (int)length;
                var type = Encoding.ASCII.GetString(bytes, offset + 4, 4);
                Require(Crc32(bytes.AsSpan(offset + 4, 4 + size)) ==
                    BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset + 8 + size, 4)), "independent source chunk CRC is exact");
                chunks.Add((type, length));
                offset += 12 + size;
                if (type == "IEND") break;
            }
            Require(offset == bytes.Length && chunks.Count >= 3 && chunks[0].Type == "IHDR" && chunks[^1].Type == "IEND",
                "synthetic source ends at the exact complete PNG chunk");
            return string.Join("; ", chunks.GroupBy(item => item.Type).Select(group =>
                $"{group.Key}:count={group.Count()},bytes={group.Sum(item => (long)item.Length)}"));
        }

        static bool IsStaticWebP(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < 12 || !bytes.StartsWith("RIFF"u8) ||
                !bytes[8..12].SequenceEqual("WEBP"u8) ||
                BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..8]) != bytes.Length - 8) return false;
            var offset = 12;
            var images = 0;
            for (var count = 0; count < 65_536 && offset <= bytes.Length - 8; count++)
            {
                var type = bytes.Slice(offset, 4);
                var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + 4)..]);
                var padded = (long)length + (length & 1U);
                if (padded > bytes.Length - offset - 8 || type.SequenceEqual("ANIM"u8) || type.SequenceEqual("ANMF"u8))
                    return false;
                if (type.SequenceEqual("VP8X"u8) && (length != 10 || (bytes[offset + 8] & 2) != 0)) return false;
                if (type.SequenceEqual("VP8 "u8) || type.SequenceEqual("VP8L"u8)) images++;
                offset += 8 + (int)padded;
            }
            return offset == bytes.Length && images == 1;
        }

        static byte[] Png(int width, int height)
        {
            using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            var raw = new byte[bitmap.ByteCount];
            new Random(0x251a).NextBytes(raw);
            for (var i = 3; i < raw.Length; i += 4) raw[i] = 255;
            for (var y = 0; y < Math.Min(100, height); y++)
                Array.Clear(raw, y * bitmap.RowBytes, Math.Min(100, width) * 4);
            Marshal.Copy(raw, 0, bitmap.GetPixels(), raw.Length);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }
        static byte[] InsertChunk(byte[] png, ReadOnlySpan<byte> type, byte[] payload)
        {
            var chunk = new byte[12 + payload.Length];
            BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)payload.Length);
            type.CopyTo(chunk.AsSpan(4, 4));
            payload.CopyTo(chunk.AsSpan(8));
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + payload.Length), Crc32(chunk.AsSpan(4, 4 + payload.Length)));
            // PNG signature + IHDR(length/type/13 bytes/CRC) = 33 bytes.
            var result = new byte[png.Length + chunk.Length];
            png.AsSpan(0, 33).CopyTo(result);
            chunk.CopyTo(result.AsSpan(33));
            png.AsSpan(33).CopyTo(result.AsSpan(33 + chunk.Length));
            return result;
        }
        static uint Crc32(ReadOnlySpan<byte> bytes)
        {
            uint crc = uint.MaxValue;
            foreach (var value in bytes)
            {
                crc ^= value;
                for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320U : 0U);
            }
            return ~crc;
        }
    }
}
