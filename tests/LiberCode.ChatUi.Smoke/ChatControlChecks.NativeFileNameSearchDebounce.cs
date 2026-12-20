using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Styling;
using Avalonia.Threading;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFileNameSearchDebounce(bool dark)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "filename-debounce";
        var root = Directory.CreateTempSubdirectory("lc-filename-debounce-");
        try
        {
            var checkout = root.CreateSubdirectory("checkout");
            var src = Path.Combine(checkout.FullName, "src.ts");
            var other = Path.Combine(checkout.FullName, "other.ts");
            File.WriteAllText(src, "src fixture");
            File.WriteAllText(other, "other fixture");
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            store.WriteSetting("project.location:" + project, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Owned filename debounce", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow
            {
                Width = 1360, Height = 900, DataContext = vm,
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
            };
            var waits = new List<(int Due, TaskCompletionSource Done, CancellationToken Token)>();
            var tick = 0;
            var hook = typeof(MainWindowViewModel).GetProperty("WaitForFilenameSearchAsync", hidden);
            hook?.SetValue(vm, (Func<TimeSpan, CancellationToken, Task>)Wait);
            window.Show();
            window.Activate();
            try
            {
                vm.SelectInspectorTabCommand.Execute("Files");
                var panel = window.FindControl<RightPanelTabs>("Inspector")!;
                var field = panel.FindControl<TextBox>("FileTreeSearchField")!;
                WaitFor(() => window.IsActive && panel.IsEffectivelyVisible && field.IsEffectivelyVisible &&
                    field.Bounds.Width > 0 && vm.IsFileTreeVisible && field.Focus(),
                    "the real owned Files filename field is mounted and focused");
                Require(vm.ActiveInspectorFile is null && vm.ActiveThread?.ThreadId == thread.ThreadId,
                    "the fixture begins in its owned Files tree with no file open");
                WaitFor(() => vm.VisibleFileTreeNodes.Any(row => !row.IsNameSearchResult && row.FullPath == src) &&
                    vm.VisibleFileTreeNodes.Any(row => !row.IsNameSearchResult && row.FullPath == other),
                    "the initial owned Files listing is settled with both fixture files");
                if (hook is null)
                {
                    // Settle one different real query so cold layout and initial enumeration
                    // cannot be mistaken for the debounce of the next physical edit.
                    Type("other");
                    WaitFor(() => Published(other) && !Published(src), "a different physical query completed in the same owned Files tree");
                }
                Console.WriteLine("Filename debounce preflight: real mounted owned Files field and private two-file project.");
                if (hook is null)
                {
                    var started = new Stopwatch();
                    double? arrived = null;
                    void Observe(object? owner, System.Collections.Specialized.NotifyCollectionChangedEventArgs change)
                    {
                        if (arrived is null && started.IsRunning && vm.FileTreeSearchQuery == " src " && Published(src))
                            arrived = started.Elapsed.TotalMilliseconds;
                    }
                    vm.VisibleFileTreeNodes.CollectionChanged += Observe;
                    try
                    {
                        started.Start();
                        Type(" src ");
                        while (arrived is null && started.Elapsed.TotalMilliseconds < 200) Step();
                    }
                    finally { vm.VisibleFileTreeNodes.CollectionChanged -= Observe; }
                    Console.WriteLine($"Filename debounce observed source row: {arrived?.ToString("F2") ?? "not published"} ms; status {vm.FileTreeSearchStatus}.");
                    Require(arrived is >= 0 and < 200 && Published(src) && !Published(other),
                        "Filename debounce inconclusive: old local scanner did not publish in the real pre-deadline window.");
                    Console.WriteLine("Filename debounce old measured: actual src result published before 200 ms.");
                    Require(false, "Filename debounce red: native filename search must not publish before its deadline.");
                    return;
                }

                Type(" src ");
                AssertPending(1, 200, "initial typed padded filename is pending");
                Advance(100);
                Type("src");
                AssertPending(1, 200, "trim-equivalent raw editor update preserves the original deadline");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Require(vm.ActiveInspectorFile is null && field.IsFocused && field.Text == "src",
                    "pending Enter does not queue a preview and raw editor ownership follows the trim");
                Advance(199);
                Require(!Published(src), "one millisecond before the original deadline still has no result");
                Advance(200);
                WaitFor(() => Published(src) && vm.FilenameKeyboardActiveRow?.FullPath == src,
                    "one matching real row publishes and remains keyboard-owned at the original deadline");

                Type("oth");
                AssertPending(2, 400, "new search starts its own deadline");
                Advance(300);
                Type("src");
                AssertPending(3, 500, "different normalized query restarts the deadline");
                Require(waits[1].Token.IsCancellationRequested, "the superseded waiting scan is cancelled");
                Advance(400);
                Require(!Published(src) && !Published(other), "superseded deadline publishes no file");
                Advance(499);
                Require(!Published(src), "replacement remains pending until its own deadline");
                Advance(500);
                WaitFor(() => Published(src) && vm.FilenameKeyboardActiveRow?.FullPath == src,
                    "the unchanged owned scanner returns only the current real filename");
                Require(!Published(other), "the superseded candidate row stays absent");

                Type("oth");
                AssertPending(4, 700, "another result is pending before panel closure");
                Advance(580);
                vm.IsRightPanelOpen = false;
                WaitFor(() => !panel.IsEffectivelyVisible && vm.FilenameKeyboardActiveRow is null,
                    "hiding the actual inspector revokes filename keyboard ownership");
                vm.IsRightPanelOpen = true;
                WaitFor(() => panel.IsEffectivelyVisible && field.IsEffectivelyVisible && field.Focus(),
                    "same-project inspector reopens its Files field without retyping");
                AssertPending(4, 700, "same-root reopen keeps the one original waiting display scan");
                Require(!waits[^1].Token.IsCancellationRequested, "retiring keyboard does not cancel same-root display");
                Advance(699);
                Require(!Published(other), "same-root reopen does not run display before its deadline");
                Advance(700);
                WaitFor(() => Published(other) && string.IsNullOrEmpty(vm.FileTreeSearchStatus),
                    "the original pending display scan completes in the same-root reopened Files tree");
                Require(!Published(src) && vm.FilenameKeyboardActiveRow is null,
                    "a same-root result may display but must not resurrect retired keyboard selection");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Step();
                Require(vm.ActiveInspectorFile is null && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "retired keyboard dispatch opens no file and sends no conversation");
                Console.WriteLine("Filename debounce reopen: same-root display completes; retired keyboard rights stay revoked.");
                Console.WriteLine("Filename debounce green: 200 ms, trim retains deadline, changed query cancels and restarts.");

                bool Published(string path) => vm.VisibleFileTreeNodes.Any(row => row.IsNameSearchResult && row.FullPath == path);

                void Type(string value)
                {
                    Require(field.IsFocused, "the physical filename editor still owns input");
                    field.SelectAll();
                    window.KeyTextInput(value);
                    WaitFor(() => field.Text == value && vm.FileTreeSearchQuery == value,
                        "actual text input updates the exact raw editor and model values");
                }

                void AssertPending(int count, int due, string reason)
                {
                    Require(waits.Count == count && waits[^1].Due == due &&
                        !Published(src) && !Published(other) && vm.FileTreeSearchStatus.Length != 0, reason);
                }

                void Advance(int next)
                {
                    tick = next;
                    foreach (var scheduled in waits.Where(scheduled => scheduled.Due <= tick))
                        scheduled.Done.TrySetResult();
                    Step();
                }

                static void Step()
                {
                    using var slice = new CancellationTokenSource(3);
                    Dispatcher.UIThread.MainLoop(slice.Token);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            async Task Wait(TimeSpan delay, CancellationToken token)
            {
                var due = checked(tick + (int)delay.TotalMilliseconds);
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                waits.Add((due, done, token));
                await done.Task.WaitAsync(token);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
