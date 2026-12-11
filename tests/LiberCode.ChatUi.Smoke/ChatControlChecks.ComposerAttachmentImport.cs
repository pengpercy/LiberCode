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
