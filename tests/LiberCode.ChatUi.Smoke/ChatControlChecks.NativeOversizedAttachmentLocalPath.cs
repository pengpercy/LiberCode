using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen useComposerAttachmentIntake.browser.test.tsx:292–419, f7090f94c93d9da1.
    internal static void NativeOversizedAttachmentLocalPath(string? denial = null, bool pasteFromClipboard = false)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const long mib = 1024L * 1024;
        const string prefix = "prefix ";
        const string suffix = "suffix";
        const string selectedText = "[replace]";
        const string draft = prefix + selectedText + suffix;
        const string peerBody = "Independent draft";
        const string project = "oversized-attachment-fixture";
        var root = Directory.CreateTempSubdirectory("oversized-attachment-path-");
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        try
        {
            var projectDir = root.CreateSubdirectory("Local files");
            var database = Path.Combine(root.FullName, "draft.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:" + project, projectDir.FullName);
            var selection = new ModelSelection("fixture-local-codex", ProviderDriverKind.Codex, "fixture-model", "");
            ProviderConfiguration? configuration = denial switch
            {
                "launcher" => new(BinaryPath: Path.Combine(root.FullName, "never-run-local-codex")),
                "server" => new(ServerUrl: "http://127.0.0.1:1"),
                _ => null,
            };
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Fixture local Codex", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")], configuration);
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            var approvalRequired = denial == "approval";
            var thread = store.CreateThread(project, "Fixture", "Attachment path fallback", selection,
                approvalRequired ? RuntimeMode.ApprovalRequired : RuntimeMode.FullAccess);
            var other = store.CreateThread(project, "Fixture", "Keep the other draft", selection, RuntimeMode.FullAccess);

            // Seed real, independently byte-verified durable data in all 100 slots.
            var original = Task.Run(async () =>
            {
                var entries = new List<ComposerQueueAttachment>();
                for (var i = 0; i < 100; i++)
                {
                    byte[] data = [(byte)i, 0x5a];
                    var entry = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(data)),
                        $"attachment-{i:D3}.bin", "application/octet-stream", data.Length);
                    using var input = new MemoryStream(data, writable: false);
                    await store.QueuedFiles.SaveAsync(entry, input, CancellationToken.None);
                    entries.Add(entry);
                }
                return entries.ToArray();
            }).GetAwaiter().GetResult();
            var failureOracles = denial == "failure-oracles";
            var initial = failureOracles
                ? draft + string.Concat(Enumerable.Repeat("\n" + new string('x', 95), 1250))
                    [..(ComposerSubmissionValidator.ProviderTurnLimit - draft.Length)]
                : draft;
            store.WriteComposerDraft(thread.ThreadId, initial, attachments: original);
            store.WriteComposerDraft(other.ThreadId, peerBody, attachments: [original[0]]);

            var vm = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(item => item.ThreadId == thread.ThreadId);
            var composer = new Composer { DataContext = vm };
            var window = owner = new Window { Width = 980, Height = 720, Content = composer };
            window.Show();
            window.Activate();
            Pump(180);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var feedback = composer.FindControl<TextBlock>("AttachmentFeedbackLabel")!;
            var card = composer.FindControl<Border>("InputCard")!;
            var tray = vm.Attachments.ToArray();
            var route = pasteFromClipboard ? "clipboard" : "drop";
            Require(vm.IsFullAccessMode == !approvalRequired && vm.Projects.Any(item => item.Id == project && !item.IsRemote && !item.IsArchived) &&
                vm.SelectedProvider?.InstanceId == selection.InstanceId &&
                ComposerAttachment.MaxCount == 100 && tray.Length == 100 && card.IsEffectivelyVisible && editor.Text == initial,
                $"the real local composer has exactly 100 durable attachments and the correct permission for {route}");
            var stagedDirectory = Path.GetDirectoryName(store.QueuedFiles.PathFor(original[0]))!;
            var stagedBefore = Directory.GetFiles(stagedDirectory).Order(StringComparer.Ordinal).ToArray();
            Require(stagedBefore.Length == 100 && editor.Focus(), "all original objects exist and the native editor owns focus");
            Select(prefix.Length, prefix.Length + selectedText.Length);

            const string archiveName = "Fight Night Round 3 (USA).7z";
            const string panoramaName = "panorama.png";
            var archive = SparseFile(archiveName, 50 * mib + 1);
            if (failureOracles)
            {
                Require(initial.Length == ComposerSubmissionValidator.ProviderTurnLimit && editor.IsFocused,
                    "the selected ordinary local route owns a native prompt at its exact submission limit");
                var guard = store.ReadComposerDraftWriteGuard(thread.ThreadId);
                var selectionBefore = (editor.CaretIndex, editor.SelectionStart, editor.SelectionEnd);
                Drop(archive);
                Require(feedback.IsEffectivelyVisible && feedback.Text == vm.AttachmentFeedback &&
                    feedback.Text is "文件附件大小不能超过 50 MB。" or "Files must be 50 MB or less.",
                    "the resolvable oversized local file reports its original size error when inserting its path would overflow");
                Unchanged();

                // Desktop Avalonia only produces supported native storage items.
                // This one loses its local file after capture but before delivery.
                var missingPath = SparseFile("disappearing archive.7z", 50 * mib + 1);
                var missingFile = window.StorageProvider.TryGetFileFromPathAsync(new Uri(missingPath)).GetAwaiter().GetResult()
                    ?? throw new InvalidOperationException("Could not capture the native fixture file.");
                Require(missingFile.TryGetLocalPath() == missingPath && new FileInfo(missingPath).Length == 50 * mib + 1,
                    "the storage item originally names the real oversized fixture");
                File.Delete(missingPath);
                Require(!File.Exists(missingPath), "the captured storage item no longer has a usable local file");
                var transfer = new DataTransfer();
                transfer.Add(DataTransferItem.CreateFile(missingFile));
                DispatchTransfer(transfer);
                Require(feedback.IsEffectivelyVisible && feedback.Text == vm.AttachmentFeedback &&
                    feedback.Text is "每条消息最多添加 100 个附件。" or "Add up to 100 attachments per message.",
                    "the unavailable local file reports the unchanged ordinary full-tray quota");
                Unchanged();
                Console.WriteLine("Native oversized file fallback: native turn limit reports size; disappeared local file reports quota.");
                return;

                void Unchanged()
                {
                    using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                    var saved = reopened.ReadFullComposerDraftState(thread.ThreadId)!.Value;
                    Require(editor.Text == initial && vm.ComposerText == initial && vm.Attachments.SequenceEqual(tray) &&
                        selectionBefore == (editor.CaretIndex, editor.SelectionStart, editor.SelectionEnd) &&
                        reopened.ReadComposerDraftWriteGuard(thread.ThreadId) == guard && saved.Body == initial &&
                        saved.Attachments.SequenceEqual(original) && reopened.ReadComposerQueue().Count == 0 &&
                        reopened.ListThreads().All(item => item.Turns.Count == 0) &&
                        Directory.GetFiles(stagedDirectory).Order(StringComparer.Ordinal).SequenceEqual(stagedBefore),
                        "either failed drop preserves selection, draft revision, attachment identities, stored objects and send state");
                }
            }
            if (denial is not null)
            {
                Require(vm.SelectedProvider?.Configuration == configuration,
                    "the selected native route really has the requested local provider configuration");
                var deniedPath = archive;
                if (denial == "symlink")
                {
                    deniedPath = Path.Combine(projectDir.FullName, "symlink to archive.7z");
                    File.CreateSymbolicLink(deniedPath, archive);
                    Require(new FileInfo(deniedPath).LinkTarget == archive && new FileInfo(archive).Length == 50 * mib + 1,
                        "the real filesystem entry is a link to the oversized fixture, not a plain oversized file");
                }
                var before = store.ReadComposerDraftWriteGuard(thread.ThreadId);
                var beforeSelection = (editor.CaretIndex, editor.SelectionStart, editor.SelectionEnd);
                Deliver(deniedPath);
                Require(editor.Text == draft && vm.ComposerText == draft && beforeSelection ==
                    (editor.CaretIndex, editor.SelectionStart, editor.SelectionEnd) &&
                    vm.Attachments.SequenceEqual(tray) && feedback.IsEffectivelyVisible &&
                    feedback.Text == vm.AttachmentFeedback &&
                    feedback.Text is "每条消息最多添加 100 个附件。" or "Add up to 100 attachments per message.",
                    $"{denial}: full-tray {route} must report the quota, not turn a denied path into prompt text");
                using var unchanged = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                var state = unchanged.ReadFullComposerDraftState(thread.ThreadId)!.Value;
                Require(unchanged.ReadComposerDraftWriteGuard(thread.ThreadId) == before &&
                    state.Body == draft && state.Attachments.SequenceEqual(original) &&
                    Directory.GetFiles(stagedDirectory).Order(StringComparer.Ordinal).SequenceEqual(stagedBefore) &&
                    unchanged.ReadComposerQueue().Count == 0 && unchanged.ListThreads().All(item => item.Turns.Count == 0),
                    $"{denial}: no persisted prompt, attachment, send or queue mutation");
                Console.WriteLine($"Native oversized {route} path denial verified: {denial}.");
                return;
            }
            var panorama = SparseFile(panoramaName, 50 * mib + 1);
            var webp = SparseFile("photo.webp", 10 * mib + 1);
            var paths = $"[{archiveName}]({Destination(archive)}) [{panoramaName}]({Destination(panorama)}) ";
            var expected = prefix + paths + suffix;
            Deliver(archive, panorama);
            Require(editor.Text == expected && vm.ComposerText == expected,
                "W1017 red: a full local draft must insert both oversized native paths as escaped references at its selection.");
            Require(vm.Attachments.SequenceEqual(tray) && !feedback.IsEffectivelyVisible && editor.IsFocused &&
                editor.CaretIndex == prefix.Length + paths.Length &&
                editor.SelectionStart == editor.CaretIndex && editor.SelectionEnd == editor.CaretIndex,
                "successful path fallback uses zero new slots, clears feedback and leaves the caret before existing suffix text");
            // The native headless run loop, not rendering alone, drives
            // the production DispatcherTimer used by ordinary composer edits.
            var persisted = System.Diagnostics.Stopwatch.StartNew();
            while (store.ReadFullComposerDraftState(thread.ThreadId)?.Body != expected &&
                   persisted.Elapsed < TimeSpan.FromSeconds(5))
            {
                using var slice = new CancellationTokenSource(TimeSpan.FromMilliseconds(35));
                Avalonia.Threading.Dispatcher.UIThread.MainLoop(slice.Token);
                Pump(10);
            }
            Require(store.ReadFullComposerDraftState(thread.ThreadId)?.Body == expected,
                "the production draft debounce persists the inserted paths without submitting");
            vm.SelectThreadCommand.Execute(vm.Threads.Single(item => item.ThreadId == other.ThreadId));
            WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && editor.Text == peerBody,
                "navigation restores the independent draft without submitting");
            using (var reloaded = SqliteOrchestrationEngine.OpenCurrentSchema(database))
                Require(reloaded.ReadFullComposerDraftState(thread.ThreadId)?.Body == expected,
                    "the edited local draft persists over normal navigation without invoking a submit action");
            vm.SelectThreadCommand.Execute(vm.Threads.Single(item => item.ThreadId == thread.ThreadId));
            WaitFor(() => vm.ActiveThread?.ThreadId == thread.ThreadId && editor.Text == expected,
                "returning to the original conversation restores the local path draft");
            Require(editor.Focus(), "the native editor owns focus before the next transfer");
            var revision = store.ReadComposerDraftWriteGuard(thread.ThreadId);

            Select(1, 5);
            var cursor = (editor.CaretIndex, editor.SelectionStart, editor.SelectionEnd);
            Deliver(webp);
            Require(editor.Text == expected && vm.ComposerText == expected && vm.Attachments.SequenceEqual(tray) &&
                cursor == (editor.CaretIndex, editor.SelectionStart, editor.SelectionEnd) &&
                feedback.IsEffectivelyVisible && feedback.Text == vm.AttachmentFeedback &&
                feedback.Text is "每条消息最多添加 100 个附件。" or "Add up to 100 attachments per message.",
                "a WebP below the source compression ceiling does not fallback; its visible feedback is the full-tray limit");
            Require(store.ReadComposerDraftWriteGuard(thread.ThreadId) == revision &&
                Directory.GetFiles(stagedDirectory).Order(StringComparer.Ordinal).SequenceEqual(stagedBefore) &&
                new FileInfo(archive).Length == 50 * mib + 1 && new FileInfo(panorama).Length == 50 * mib + 1 &&
                new FileInfo(webp).Length == 10 * mib + 1,
                "the blocked drop leaves draft revision and files alone; neither fallback creates an upload snapshot");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var saved = reopened.ReadFullComposerDraftState(thread.ThreadId)!.Value;
            var peer = reopened.ReadFullComposerDraftState(other.ThreadId)!.Value;
            Require(saved.Body == expected && saved.Attachments.SequenceEqual(original) &&
                saved.Attachments.All(entry => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(
                    reopened.QueuedFiles.PathFor(entry)))) == entry.Hash) &&
                peer.Body == peerBody && peer.Attachments.SequenceEqual([original[0]]) &&
                reopened.ReadComposerQueue().Count == 0 && reopened.ListThreads().All(item => item.Turns.Count == 0),
                "only the owned prompt changes; ordered attachments, the peer draft, turn history and send queue are untouched");
            Console.WriteLine($"Native oversized attachment {route}: escaped local paths at full quota, compressible WebP refused.");

            void Select(int begin, int end)
            {
                editor.CaretIndex = end;
                editor.SelectionStart = begin;
                editor.SelectionEnd = end;
                Require(editor.SelectionStart == begin && editor.SelectionEnd == end, "the fixture has a real editor selection");
            }

            string SparseFile(string name, long size)
            {
                var path = Path.Combine(projectDir.FullName, name);
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                stream.SetLength(size);
                return path;
            }

            void Drop(params string[] paths) => DispatchTransfer(CreateFiles(paths));

            void Deliver(params string[] paths)
            {
                if (!pasteFromClipboard)
                {
                    Drop(paths);
                    return;
                }
                var transfer = CreateFiles(paths);
                var plain = new DataTransferItem();
                var names = string.Join("\n", paths.Select(Path.GetFileName));
                plain.SetText(names);
                transfer.Add(plain);
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Native clipboard unavailable.");
                clipboard.SetDataAsync(transfer).GetAwaiter().GetResult();
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == names && editor.IsFocused,
                    "the native clipboard advertises the selected filenames while the exact editor owns focus");
                var before = editor.Text;
                var modifier = ClipboardModifier(Key.V);
                window.KeyPress(Key.V, modifier, PhysicalKey.V, null);
                window.KeyRelease(Key.V, modifier, PhysicalKey.V, null);
                WaitFor(() => !vm.IsAttachmentImporting && (editor.Text != before || feedback.IsEffectivelyVisible && !string.IsNullOrEmpty(feedback.Text)),
                    "physical clipboard paste has settled with an exact editor edit or a visible refusal");
            }

            DataTransfer CreateFiles(string[] paths)
            {
                var transfer = new DataTransfer();
                foreach (var path in paths)
                {
                    var file = window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)).GetAwaiter().GetResult()
                        ?? throw new InvalidOperationException("Could not open the real local fixture path.");
                    if (denial is not null) Require(file.TryGetLocalPath() == path,
                        "native storage transfers exactly the selected filename without dereferencing it");
                    transfer.Add(DataTransferItem.CreateFile(file));
                }
                return transfer;
            }

            void DispatchTransfer(DataTransfer transfer)
            {
                var over = Dispatch(DragDrop.DragOverEvent);
                var drop = Dispatch(DragDrop.DropEvent);
                Require(over.Handled && over.DragEffects == DragDropEffects.Copy && drop.Handled,
                    "native routed file transfer reaches the mounted input card");
                WaitFor(() => !vm.IsAttachmentImporting, "the native file drop completes");
                Pump(100);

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
                        _ => throw new InvalidOperationException("Unexpected installed Avalonia native drag event signature.")
                    }).ToArray();
                    var delivery = (DragEventArgs)factory.Invoke(parameters);
                    delivery.DragEffects = DragDropEffects.Copy;
                    card.RaiseEvent(delivery);
                    return delivery;
                }
            }
        }
        finally
        {
            owner?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            root.Delete(recursive: true);
        }

        static string Destination(string path) => Uri.EscapeDataString(path.Replace('\\', '/'))
            .Replace("%2F", "/", StringComparison.Ordinal).Replace("%3A", ":", StringComparison.Ordinal);
    }
}
