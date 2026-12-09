using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 AttachmentFilePreview.browser.test.tsx at 15a3ce8, lines 502 and 523.
    private static void InspectorFileClipboard()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-inspector-complete-copy-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "test.db"));
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("checkout").FullName;
            var otherRoot = fixture.CreateSubdirectory("other").FullName;
            const string project = "copy-fixture";
            store.WriteSetting($"project.location:{project}", root);
            store.WriteSetting("project.location:other", otherRoot);
            var thread = store.CreateThread(project, "Fixture", "Copy authorized file", Selection);
            var other = store.CreateThread("other", "Fixture", "Different checkout", Selection);
            var text = string.Concat(Enumerable.Range(0, 10_000).Select(i => $"line-{i}" + (i % 2 == 0 ? "\r\n" : "\n"))) + "最后一行 🚀";
            var path = Path.Combine(root, "whole.txt");
            var binary = Path.Combine(root, "binary.txt");
            var large = Path.Combine(root, "large.txt");
            var media = Path.Combine(root, "photo.png");
            File.WriteAllText(path, text);
            File.WriteAllBytes(binary, "invalid\0text"u8.ToArray());
            using (var largeFile = File.Create(large)) largeFile.SetLength(PreviewTextDecoder.MaximumBytes + 1);
            File.WriteAllBytes(media, "not a raster"u8.ToArray());

            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            workspace = vm;
            var inspector = new RightPanelTabs { DataContext = vm };
            window = new Window { Width = 810, Height = 585, DataContext = vm, Content = inspector };
            window.Show();
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            const string sentinel = "unchanged clipboard";
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            Open(path);
            var copy = inspector.FindControl<Button>("CopyInspectorContents")!;
            var status = inspector.FindControl<TextBlock>("InspectorCopyStatus")!;
            Await(() => vm.InspectorFileLines.Count > 0 && vm.InspectorFileText.Contains("line-0", StringComparison.Ordinal));
            Require(copy.IsEffectivelyVisible && !vm.InspectorFileText.Contains("最后一行", StringComparison.Ordinal) && Read() == sentinel,
                "partial native preview is mounted and has not touched the system clipboard");
            Click(window, copy);
            Await(() => IsResult("已复制文件内容。", "File contents copied."));
            Require(Read() == text && status.IsEffectivelyVisible,
                "copy gives the entire authorized file, unrenumbered with original mixed line endings");

            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            var writes = 0;
            inspector.InspectorClipboardWriter = value =>
            {
                Require(value == text, "a denying clipboard receives the whole original text exactly");
                writes++;
                return Task.FromException<bool>(new UnauthorizedAccessException("fixture denied"));
            };
            Click(window, copy);
            Await(() => IsResult("无法复制文件内容。", "Could not copy file."));
            Require(writes == 1 && Read() == sentinel && status.IsEffectivelyVisible,
                "denial is visible and never reports a copied result");

            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            inspector.InspectorClipboardWriter = _ => { writes++; return pending.Task; };
            Click(window, copy);
            Await(() => writes == 2 && !copy.IsEnabled);
            Click(window, copy);
            Require(writes == 2, "another copy never starts while the clipboard is still writing");
            pending.TrySetResult(true);
            Await(() => !vm.CopyingInspectorContents);

            inspector.InspectorClipboardWriter = _ => { writes++; return Task.FromResult(true); };
            var switched = false;
            // Copy publishes its busy state after capturing the original scope,
            // before filesystem validation. A fast read may otherwise win a
            // race with switching after the headless pointer event returns.
            void SwitchAfterCapture(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName != nameof(vm.CopyingInspectorContents) || !vm.CopyingInspectorContents || switched) return;
                switched = true;
                vm.ActiveThread = other;
            }
            vm.PropertyChanged += SwitchAfterCapture;
            try { Click(window, copy, settleMs: 0); }
            finally { vm.PropertyChanged -= SwitchAfterCapture; }
            Await(() => !vm.CopyingInspectorContents);
            Require(switched && vm.ActiveThread?.ThreadId == other.ThreadId &&
                writes == 2 && Read() == sentinel && vm.InspectorCopyFeedback.Length == 0,
                "switching to another checkout after capture and before validation cannot write stale text");

            vm.ActiveThread = thread;
            Open(binary);
            Click(window, copy);
            Await(() => IsResult("此文件包含二进制数据，无法以文本显示。", "This file contains binary data and cannot be shown as text."));
            Open(large);
            Click(window, copy);
            Await(() => IsResult("文件超过 1 MB，无法复制完整内容。", "This file exceeds 1 MB. Its complete contents cannot be copied."));
            Open(media);
            Click(window, copy);
            Await(() => IsResult("只能复制当前工作区内的本地文本文件。", "Only local text files in the current workspace can be copied."));
            Require(writes == 2 && Read() == sentinel,
                "binary, oversized and media attempts decline without writing clipboard");

            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            bool IsResult(string chinese, string english) => vm.InspectorCopyFeedback == chinese || vm.InspectorCopyFeedback == english;
            void Open(string target)
            {
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(target), target, null, "", ""));
                Pump(125);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, []);
            fixture.Delete(recursive: true);
        }

        static void Await(Func<bool> predicate)
        {
            for (var i = 0; i < 100 && !predicate(); i++) Pump(25);
            Require(predicate(), "native file clipboard flow reached the expected state");
        }
    }
}
