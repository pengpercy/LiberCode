using System.Reflection;
using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ComposerAttachmentImport()
    {
        ComposerDeviceMediaInput();
        VerifyComposerSendOwnershipAcrossDraftSwitch();
        var fixture = Directory.CreateTempSubdirectory("libercode-attachment-preparation-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "composer.db"));
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
            var thread = store.CreateThread("fixture", "Fixture", "Draft to preserve", selection);
            var workspace = new MainWindowViewModel(store, staticPreview: false) { ActiveThread = thread };
            workspace.ComposerText = "Keep this unsent draft.";
            const BindingFlags access = BindingFlags.Instance | BindingFlags.NonPublic;
            var workspaceType = typeof(MainWindowViewModel);
            var attachmentType = typeof(ComposerAttachment);
            object Begin() => workspaceType.GetMethod("BeginComposerImport", access)!.Invoke(workspace, [])!;
            Task Prepare(object import, string name, Stream source) =>
                (Task)workspaceType.GetMethod("PrepareComposerAttachmentAsync", access)!.Invoke(workspace, [import, name, source])!;
            void End(object import) => workspaceType.GetMethod("EndComposerImport", access)!.Invoke(workspace, [import]);
            var composer = new Composer { DataContext = workspace };
            var window = new Window { Width = 800, Height = 550, Content = composer };
            window.Show();
            try
            {
                var root = (string)typeof(ComposerAttachment).GetField("DraftRoot", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
                var progress = composer.FindControl<ProgressBar>("AttachmentImportProgress")!;
                var cancel = composer.FindControl<Button>("CancelAttachmentImport")!;
                var composerDraft = "Keep this unsent draft.";
                var sourcePath = Path.Combine(fixture.FullName, "original.txt");
                var bytes = "A validated existing attachment.\n"u8.ToArray();
                File.WriteAllBytes(sourcePath, bytes);
                using (var source = File.OpenRead(sourcePath))
                {
                    var import = Begin();
                    try
                    {
                        var prepare = Prepare(import, "original.txt", source);
                        WaitFor(() => prepare.IsCompleted, "completed original attachment preparation");
                        prepare.GetAwaiter().GetResult();
                    }
                    finally { End(import); }
                }
                var original = workspace.Attachments.Single();
                Require(attachmentType.GetProperty("QueueSnapshot", access)!.GetValue(original) is not null &&
                    attachmentType.GetProperty("LocalPath", access)!.GetValue(original) is string localPath &&
                    File.ReadAllBytes(localPath).SequenceEqual(bytes), "a normal file reaches the byte-verified durable draft");
                var draftFiles = SnapshotTemp();

                using (var source = new PausedAttachmentSource(fail: false))
                {
                    var import = Begin();
                    try
                    {
                        Require(!progress.IsEffectivelyVisible, "opening a picker or ordinary text paste does not flash a progress row");
                        var prepare = Prepare(import, "partial.txt", source);
                        WaitFor(() => progress.IsEffectivelyVisible && !progress.IsIndeterminate && progress.Value > 0,
                            "composer exposes measured progress while a file is still being read");
                        Require(cancel.IsEffectivelyVisible && cancel.IsEnabled, "the actual composer offers cancellation");
                        Click(window, cancel);
                        WaitFor(() => prepare.IsCompleted, "the cancel button releases a pending read");
                        try
                        {
                            prepare.GetAwaiter().GetResult();
                            throw new InvalidOperationException("Canceled import unexpectedly succeeded.");
                        }
                        catch (OperationCanceledException) { }
                    }
                    finally { End(import); }
                }
                Pump(60);
                Require(!progress.IsEffectivelyVisible && !cancel.IsEffectivelyVisible && workspace.HasAttachmentFeedback,
                    "cancel ends progress visibly and keeps an explicit status");
                Require(workspace.ComposerText == composerDraft && workspace.Attachments.Single() == original &&
                    !SnapshotTemp().Except(draftFiles).Any(), "cancelling preserves text and durable attachments without partial staging");

                using (var source = new PausedAttachmentSource(fail: true))
                {
                    var import = Begin();
                    try
                    {
                        var prepare = Prepare(import, "fault.txt", source);
                        WaitFor(() => prepare.IsCompleted, "a failed file read finishes");
                        try
                        {
                            prepare.GetAwaiter().GetResult();
                            throw new InvalidOperationException("Faulted import unexpectedly succeeded.");
                        }
                        catch (IOException) { }
                    }
                    finally { End(import); }
                }
                Require(workspace.ComposerText == composerDraft && workspace.Attachments.Single() == original &&
                    !SnapshotTemp().Except(draftFiles).Any() && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "I/O failure leaves both draft and old attachment unchanged, without sending");
                var secondThread = store.CreateThread("fixture", "Fixture", "Different draft", selection);
                var grouped = workspaceType.GetField("_composerDraftOperations", access)?.GetValue(workspace);
                Require(grouped is not null, "the native composer owns its pending attachment work per draft");
                var start = grouped!.GetType().GetMethod("Begin")!;
                IDisposable Operation(string id) => (IDisposable)start.Invoke(grouped, [id, CancellationToken.None])!;
                static CancellationToken Token(IDisposable op) =>
                    (CancellationToken)op.GetType().GetProperty("Token")!.GetValue(op)!;
                using var checkA = Operation(thread.ThreadId);
                using var checkB = Operation(thread.ThreadId);
                using var independent = Operation(secondThread.ThreadId);
                workspace.ActiveThread = secondThread;
                Require(Token(checkA).IsCancellationRequested && Token(checkB).IsCancellationRequested &&
                    !Token(independent).IsCancellationRequested, "switching conversation cancels only the old draft's attachment checks");
                workspace.ActiveThread = thread;
                Require(workspace.ComposerText == composerDraft && workspace.Attachments.Single() == original,
                    "cancelling attachment checks does not discard the saved draft or attachment");
                HashSet<string> SnapshotTemp() => Directory.Exists(root) ? Directory.GetFiles(root).ToHashSet() : [];
            }
            finally
            {
                window.Close();
                workspaceType.GetMethod("CloseOrchestration", access)!.Invoke(workspace, []);
            }
        }
        finally { fixture.Delete(recursive: true); }
        Console.WriteLine("Composer attachment preparation: measured progress and cancel, checksum-verified local snapshot, no partial staging.");
    }

    private static void VerifyComposerSendOwnershipAcrossDraftSwitch()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-composer-send-ownership-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "drafts.db"));
            var model = new ModelDescriptor("fixture-model", "Fixture model", ProviderDriverKind.Codex, [], "");
            var selection = new ModelSelection("fixture-ownership", model.Driver, model.Id, "");
            ProviderInstanceInfo[] catalog = [new(selection.InstanceId, model.Driver, "Fixture", "", true, true, [model])];
            var a = store.CreateThread("fixture", "Fixture", "Draft A", selection);
            var b = store.CreateThread("fixture", "Fixture", "Draft B", selection);
            var workspace = new MainWindowViewModel(store, staticPreview: true);
            var workspaceType = typeof(MainWindowViewModel);
            const BindingFlags access = BindingFlags.Instance | BindingFlags.NonPublic;
            workspaceType.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, catalog);

            var enteredA = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var enteredB = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            Func<ComposerAttachment, CancellationToken, Task<AttachmentSnapshotStatus>> verifier = async (file, token) =>
            {
                calls++;
                var isA = file.Name == "ownership-a.txt";
                (isA ? enteredA : enteredB).TrySetResult(token);
                // Model an async verifier whose continuation has not yet
                // finished despite cancellation. No time or IO race decides this order.
                await (isA ? releaseA.Task : releaseB.Task);
                token.ThrowIfCancellationRequested();
                return AttachmentSnapshotStatus.Unavailable;
            };
            workspaceType.GetProperty("ComposerSnapshotVerifier", access)!.SetValue(workspace, verifier);
            var fromQueue = typeof(ComposerAttachment).GetMethod("FromQueue", BindingFlags.Static | BindingFlags.NonPublic)!;
            var send = workspace.SendPromptCommand;
            Task? pendingA = null, pendingB = null;
            try
            {
                Use(a, "ownership-a.txt");
                pendingA = send.ExecuteAsync(null);
                Require(enteredA.Task.IsCompletedSuccessfully && !pendingA.IsCompleted,
                    "draft A begins attachment verification before the switch");
                workspace.ActiveThread = b;
                Use(b, "ownership-b.txt");
                Require(enteredA.Task.Result.IsCancellationRequested && !pendingA.IsCompleted,
                    "switch cancels A but its verifier has not yet unwound");
                Require(send.CanExecute(null), "draft B can send while cancelled draft A is still unwinding");
                pendingB = send.ExecuteAsync(null);
                Require(enteredB.Task.IsCompletedSuccessfully && !pendingB.IsCompleted,
                    "draft B independently reaches its own attachment verifier");
                Require(send.ExecuteAsync(null).IsCompletedSuccessfully && calls == 2,
                    "draft B rejects same-draft reentry before A unwinds");

                releaseA.SetResult();
                WaitFor(() => pendingA.IsCompleted, "draft A exits while B is still checking");
                pendingA.GetAwaiter().GetResult();
                Require(!enteredB.Task.Result.IsCancellationRequested && !pendingB.IsCompleted && !workspace.HasAttachmentFeedback,
                    "draft A's stale completion does not cancel B or leak its feedback");
                Require(send.ExecuteAsync(null).IsCompletedSuccessfully && calls == 2,
                    "draft A's stale completion cannot release B's same-draft guard");
                releaseB.SetResult();
                WaitFor(() => pendingB.IsCompleted, "draft B finishes after its own release");
                pendingB.GetAwaiter().GetResult();
                Require(workspace.ComposerText == "Draft B" && workspace.HasAttachmentFeedback &&
                    store.GetThread(a.ThreadId)!.Turns.Count == 0 && store.GetThread(b.ThreadId)!.Turns.Count == 0,
                    "failure belongs only to the current draft; neither draft dispatches");
            }
            finally
            {
                releaseA.TrySetResult();
                releaseB.TrySetResult();
                if (pendingA is not null) WaitFor(() => pendingA.IsCompleted, "draft A fixture cleanup");
                if (pendingB is not null) WaitFor(() => pendingB.IsCompleted, "draft B fixture cleanup");
                workspaceType.GetMethod("CloseOrchestration", access)!.Invoke(workspace, []);
            }

            void Use(ThreadRecord thread, string name)
            {
                workspace.ActiveThread = thread;
                workspace.SelectedProvider = catalog[0];
                workspace.SelectedModel = model;
                workspace.SelectedEffort = "";
                workspace.ComposerText = thread.Title;
                var bytes = System.Text.Encoding.UTF8.GetBytes(name);
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                var descriptor = new ComposerQueueAttachment(hash, name, "text/plain", bytes.Length);
                var files = store.QueuedFiles;
                var cached = files.PathFor(descriptor);
                Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
                File.WriteAllBytes(cached, bytes);
                workspace.Attachments.Add((ComposerAttachment)fromQueue.Invoke(null, [files, descriptor])!);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }

    private sealed class PausedAttachmentSource(bool fail) : Stream
    {
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => 8 * 65_536;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position == 0)
            {
                buffer.Span.Fill(0x61);
                return _position = buffer.Length;
            }
            if (fail) throw new IOException("fixture read failure");
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}
