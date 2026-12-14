using System.ComponentModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // copyTextWithHaptic.test.ts:63. Only the headless platform clipboard is touched.
    internal static void NativePendingFileCopy()
    {
        const string link = "https://example.com/link";
        const string file = "Older file\r\n完整内容\n";
        var temp = Directory.CreateTempSubdirectory("libercode-pending-copy-");
        try
        {
            var checkout = temp.CreateSubdirectory("checkout");
            var path = Path.Combine(checkout.FullName, "notes.txt");
            File.WriteAllText(path, file);
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("project.location:copy", checkout.FullName);
            var thread = store.CreateThread("copy", "Fixture", "Clipboard", Selection);
            store.AppendTurn(thread.ThreadId, link, "Settled reply", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            var panel = new RightPanelTabs { DataContext = vm, Width = 610 };
            DockPanel.SetDock(panel, Dock.Right);
            var timeline = new MessagesTimeline { DataContext = vm };
            var layout = new DockPanel { Children = { panel, timeline } };
            var window = new Window { Width = 1250, Height = 690, Content = layout, DataContext = vm };
            var launches = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launches.Add);
            try
            {
                window.Show();
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
                clipboard.SetTextAsync("before").GetAwaiter().GetResult();
                string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("notes.txt", path, null, "", ""));
                var copy = panel.FindControl<Button>("CopyInspectorContents")!;
                FindTextBlock? Prompt() => timeline.GetVisualDescendants().OfType<FindTextBlock>()
                    .SingleOrDefault(t => t.ChatPlainText == link && t.IsEffectivelyVisible);
                WaitFor(() => copy.IsEffectivelyVisible && copy.IsEffectivelyEnabled && copy.Bounds.Width > 0 &&
                    vm.InspectorFileLines.Count > 0 && Prompt() is not null, "real Files toolbar and chat selection mounted");
                var keys = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(g => g.Key == Key.C)
                    .KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var copiedDuringValidation = false;
                DuringValidation(() =>
                {
                    CopySelection(window, Prompt()!);
                    copiedDuringValidation = vm.CopyingInspectorContents && Read() == link;
                });
                Require(copiedDuringValidation && launches.Count == 0,
                    "real chat Mod+C writes the authored link while the prior file copy is pending");
                Require(Read() == link && vm.InspectorCopyFeedback.Length == 0,
                    "late file validation cannot overwrite the newer chat selection or claim success");

                Click(window, copy);
                WaitFor(() => !vm.CopyingInspectorContents && Read() == file && Copied(),
                    "the next explicit file copy still writes the exact original text");

                // Another view's independent selection must not revoke this window's ticket.
                var otherText = new FindTextBlock { ChatPlainText = "Other window" };
                var other = new Window { Width = 300, Height = 170, Content = otherText };
                try
                {
                    other.Show();
                    Pump(80);
                    var copiedElsewhere = false;
                    DuringValidation(() =>
                    {
                        CopySelection(other, otherText);
                        copiedElsewhere = other.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == "Other window";
                    });
                    Require(copiedElsewhere && Read() == file && Copied(), "another window cannot cancel this file copy");
                }
                finally { other.Close(); }

                // Once the writer is entered, a later selection must not undo or repeat that handoff.
                var handedOff = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var submitted = new List<string>();
                panel.InspectorClipboardWriter = value => { submitted.Add(value); return handedOff.Task; };
                Click(window, copy);
                WaitFor(() => submitted.Count > 0 && vm.CopyingInspectorContents, "the file reached the platform writer");
                CopySelection(window, Prompt()!);
                handedOff.SetResult(true);
                WaitFor(() => !vm.CopyingInspectorContents, "the accepted handoff finishes normally");
                Require(submitted.SequenceEqual([file]) && Copied() && Read() == link && launches.Count == 0 &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 1, "no retry, navigation or send after handoff");
                Console.WriteLine("Native pending copy: chat selection wins before file handoff; retry, separate window and submitted write preserved.");

                bool Copied() => vm.InspectorCopyFeedback is "已复制文件内容。" or "File contents copied.";

                void CopySelection(Window owner, FindTextBlock block)
                {
                    Require(block.Focus(), "the live selection owns keyboard input");
                    block.SelectAll();
                    owner.KeyPress(Key.C, keys, PhysicalKey.C, null);
                    owner.KeyRelease(Key.C, keys, PhysicalKey.C, null);
                }

                void DuringValidation(Action act)
                {
                    // Busy is published after owner capture but strictly before the first file check.
                    var entered = false;
                    void OnBusy(object? sender, PropertyChangedEventArgs e)
                    {
                        if (e.PropertyName != nameof(vm.CopyingInspectorContents) || !vm.CopyingInspectorContents || entered) return;
                        entered = true;
                        act();
                    }
                    vm.PropertyChanged += OnBusy;
                    try { Click(window, copy, settleMs: 0); }
                    finally { vm.PropertyChanged -= OnBusy; }
                    Require(entered, "the real toolbar click captured a local file copy");
                    WaitFor(() => !vm.CopyingInspectorContents, "the original file copy settled");
                    Pump(50);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm, null);
            }
        }
        finally { temp.Delete(recursive: true); }
    }
}
