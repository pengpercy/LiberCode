using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAttachmentSendEdits()
    {
        // preparingComposerImages.test.ts:65, applied to an already staged local draft.
        // No actual dispatch: the second file is an unconditional verifier rejection.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string prompt = "read these";
        using var fixture = new TempInspectorFindDirectory();
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        var model = new ModelDescriptor("fixture-model", "Offline", ProviderDriverKind.Codex, ["medium", "high"], "medium");
        var selection = new ModelSelection("fixture-edits", model.Driver, model.Id, "medium");
        var thread = store.CreateThread("fixture", "Local", "Staged files", selection);
        var vm = new MainWindowViewModel(store, staticPreview: true);
        var vmType = typeof(MainWindowViewModel);
        ProviderInstanceInfo[] catalog = [new(selection.InstanceId, model.Driver, "Offline", "", true, true, [model])];
        vmType.GetProperty(nameof(vm.Providers))!.SetValue(vm, catalog);
        vm.ActiveThread = null;
        vm.ActiveThread = thread;
        vm.ComposerText = prompt;
        var first = Stage("notes.txt");
        var stop = Stage("unavailable.txt");
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 820, Height = 580, Content = composer };
        window.Show();
        try
        {
            Pump(200);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            var feedback = composer.FindControl<TextBlock>("AttachmentFeedbackLabel")!;
            Require(editor.IsEffectivelyVisible && send.IsEffectivelyVisible && send.IsEnabled &&
                vm.SelectedEffort == "medium" && vm.PickerEfforts.Count == 2, "the real draft has an editable model and a send action");
            Check("text", true, () =>
            {
                Require(editor.Focus(), "the draft remains editable during a local file check");
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = prompt.Length;
                window.KeyTextInput("x");
                Pump(70);
                Require(vm.ComposerText == prompt + "x", "typing changed the pending draft");
                window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                Pump(70);
            });
            Check("option", true, () =>
            {
                Choose("high");
                Choose("medium");
            });
            Check("remove", true, () =>
            {
                var remove = composer.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    button.Command == vm.RemoveAttachmentCommand && ReferenceEquals(button.CommandParameter, stop));
                Click(window, remove);
                Require(vm.Attachments.Single() == first, "the mounted chip removes the second file");
                vm.Attachments.Add(stop);
            });
            Check("progress", false, () =>
            {
                vm.ComposerText = prompt;
                Choose("medium");
                var progress = vmType.GetMethod("SetAttachmentReadProgress", hidden)!;
                progress.Invoke(vm, [45]);
                Require(vm.AttachmentImportPercent == 45, "only the read progress changed");
                progress.Invoke(vm, [null]);
            });

            void Choose(string value)
            {
                vm.SelectEffortCommand.Execute(vm.PickerEfforts.Single(level => level.Value == value));
                Require(vm.SelectedEffort == value, "the current model accepted this effort");
            }

            void Check(string kind, bool edited, Action whileChecking)
            {
                var release = new TaskCompletionSource<AttachmentSnapshotStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
                var calls = 0;
                Func<ComposerAttachment, CancellationToken, Task<AttachmentSnapshotStatus>> verify = (file, _) =>
                    ++calls == 1 && ReferenceEquals(file, first) ? release.Task : Task.FromResult(AttachmentSnapshotStatus.Unavailable);
                vmType.GetProperty("ComposerSnapshotVerifier", hidden)!.SetValue(vm, verify);
                vm.AttachmentFeedback = "";
                // Dismissing the last warning moves the primary row. Wait for layout before hit testing.
                Pump(90);
                WaitFor(() => !feedback.IsEffectivelyVisible && send.IsEffectivelyVisible && send.IsEffectivelyEnabled &&
                    send.Bounds.Width > 0 && send.Bounds.Height > 0 && window.InputHitTest(Center(send, window)) is Avalonia.Visual hit &&
                    (hit == send || send.IsVisualAncestorOf(hit)), "the mounted send button owns its new center");
                Click(window, send);
                try
                {
                    Require(calls == 1 && vm.SendPromptCommand.IsRunning, "explicit send pauses inside the first local file verification");
                    whileChecking();
                    Require(editor.Text == prompt && vm.ComposerText == prompt && vm.SelectedEffort == "medium" &&
                        vm.Attachments.SequenceEqual([first, stop]), "the visible draft returned to the same values before verification resumed");
                }
                finally { release.TrySetResult(AttachmentSnapshotStatus.Available); }
                WaitFor(() => !vm.SendPromptCommand.IsRunning, "the pending verification completed without sending");
                Pump(75);
                Require(vm.SendPromptCommand.ExecutionTask is { IsCompletedSuccessfully: true } && feedback.IsEffectivelyVisible &&
                    feedback.Text == vm.AttachmentFeedback && vm.ComposerText == prompt && vm.Attachments.SequenceEqual([first, stop]) &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0 && store.ReadComposerQueue().Count == 0,
                    "the real draft remains visible and neither dispatches nor queues");
                var retry = feedback.Text is "验证附件时输入有改动，请再发送一次。" or
                    "The input changed while checking attachments. Send it again when ready.";
                Console.WriteLine($"Pending attachment check: {kind}, checks={calls}, retry={retry}, queued=0, turns=0.");
                Require(retry == edited && calls == (edited ? 1 : 2),
                    "real draft edits invalidate the earlier send even after reversal; progress alone does not");
            }
        }
        finally
        {
            window.Close();
            vmType.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        ComposerAttachment Stage(string name)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(name);
            var descriptor = new ComposerQueueAttachment(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
                name, "text/plain", bytes.Length);
            var path = store.QueuedFiles.PathFor(descriptor);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
            var file = (ComposerAttachment)typeof(ComposerAttachment).GetMethod("FromQueue", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, [store.QueuedFiles, descriptor])!;
            vm.Attachments.Add(file);
            return file;
        }
    }
}
