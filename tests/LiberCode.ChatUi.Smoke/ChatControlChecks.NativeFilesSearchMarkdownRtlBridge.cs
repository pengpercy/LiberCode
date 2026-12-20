using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesSearchMarkdownRtlBridge(bool dark)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "filename-rtl-bridge";
        const string heading = "للنمو والتقوية";
        const string firstTail = "، Haarserum 100 مل، 14,95 €. سيروم مخصص للشعر الطويل بالكافيين، أغلى واحد في القائمة.";
        const string secondTail = "، زيت إكليل الجبل للفروة والشعر، موجه للشعر اللي بيخف.";
        const string source = "## " + heading + "\n\n- **Plantur**" + firstTail + "\n- **Bali Curls**" + secondTail;
        var root = Directory.CreateTempSubdirectory("lc-files-search-rtl-bridge-");
        try
        {
            var checkout = root.CreateSubdirectory("checkout");
            var target = Path.Combine(checkout.FullName, "mixed.md");
            var decoy = Path.Combine(checkout.FullName, "unrelated.md");
            var utf8 = new UTF8Encoding(false, true);
            var targetBytes = utf8.GetBytes(source);
            var decoyBytes = utf8.GetBytes("another actual Markdown file");
            File.WriteAllBytes(target, targetBytes);
            File.WriteAllBytes(decoy, decoyBytes);
            var db = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("project.location:" + project, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Files query to rendered Markdown", Selection);
            var workspace = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var writes = 0;
            Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = (_, _, _) =>
            {
                Interlocked.Increment(ref writes);
                return Task.FromResult(WorkspaceTextSaveOutcome.Unavailable);
            };
            typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(workspace, writer);

            var elapsed = 0;
            var requests = 0;
            int? due = null;
            var timer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var hook = typeof(MainWindowViewModel).GetProperty("WaitForFilenameSearchAsync", hidden)
                ?? throw new InvalidOperationException("The exact combined tree must expose its filename timer test seam.");
            hook.SetValue(workspace, (Func<TimeSpan, CancellationToken, Task>)((delay, token) =>
            {
                requests++;
                due = checked(elapsed + (int)delay.TotalMilliseconds);
                return timer.Task.WaitAsync(token);
            }));
            var window = new MainWindow
            {
                DataContext = workspace, Width = 1360, Height = 900,
                FlowDirection = FlowDirection.LeftToRight,
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
            };
            try
            {
                window.Show();
                window.Activate();
                workspace.SelectInspectorTabCommand.Execute("Files");
                var pane = window.FindControl<RightPanelTabs>("Inspector")!;
                var field = pane.FindControl<TextBox>("FileTreeSearchField")!;
                var editor = pane.FindControl<TextBox>("InspectorTextEditor")!;
                var edit = pane.FindControl<Button>("EditInspectorText")!;
                var preview = pane.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
                var host = pane.FindControl<Border>("InspectorMarkdownHost")!;
                WaitFor(() => window.IsActive && pane.IsEffectivelyVisible && ReferenceEquals(pane.DataContext, workspace) &&
                    workspace.IsFileTreeVisible && field.IsEffectivelyVisible && field.Bounds.Width > 0 &&
                    workspace.VisibleFileTreeNodes.Any(row => !row.IsNameSearchResult && row.FullPath == target) &&
                    workspace.VisibleFileTreeNodes.Any(row => !row.IsNameSearchResult && row.FullPath == decoy),
                    "the native MainWindow inspector mounts both exact local fixture files");
                var searchPoint = Center(field, window);
                Require(window.InputHitTest(searchPoint) is Avalonia.Visual hit &&
                    (ReferenceEquals(field, hit) || field.IsVisualAncestorOf(hit)),
                    "the physical pointer targets the mounted filename field");
                window.MouseMove(searchPoint);
                window.MouseDown(searchPoint, MouseButton.Left);
                window.MouseUp(searchPoint, MouseButton.Left);
                WaitFor(() => field.IsFocused && string.IsNullOrEmpty(field.Text) && workspace.ActiveInspectorFile is null,
                    "the native filename field owns physical keyboard input before the scan");

                window.KeyTextInput(" mixed ");
                WaitFor(() => workspace.FileTreeSearchQuery == " mixed " && requests == 1,
                    "actual native input requests one delayed filename scan");
                Require(due == 200 && workspace.ActiveInspectorFile is null, "the sole scanner is due at 200 ms");
                Enter();
                elapsed = 199;
                Pump(65);
                Require(!timer.Task.IsCompleted && field.IsFocused && workspace.ActiveInspectorFile is null &&
                    workspace.VisibleFileTreeNodes.All(row => !row.IsNameSearchResult),
                    "physical Enter before deadline neither opens nor queues any file");
                elapsed = 200;
                Require(due == elapsed && timer.TrySetResult(), "release the single owned scan at its deterministic deadline");
                WaitFor(() => workspace.VisibleFileTreeNodes.Count(row => row.IsNameSearchResult) == 1 &&
                    workspace.FilenameKeyboardActiveRow?.FullPath == target,
                    "the one real matched filename becomes the keyboard-owned selection");
                Require(workspace.ActiveInspectorFile is null && field.IsFocused,
                    "result arrival does not replay the first Enter");
                Enter();
                WaitFor(() => workspace.ActiveInspectorFile?.FullPath == target && workspace.CanStartInspectorTextEdit &&
                    typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!.GetValue(workspace) is string raw &&
                    raw == source && edit.IsEffectivelyVisible && edit.Bounds.Width > 0,
                    "physical Enter after deadline opens only the exact owned local Markdown file");

                Click(window, edit);
                WaitFor(() => editor.IsEffectivelyVisible && editor.Text == source && preview.IsEffectivelyEnabled &&
                    preview.IsEffectivelyVisible && preview.IsChecked != true,
                    "the existing native source editor exposes the original authored bytes as text");
                Click(window, preview);
                WaitFor(() => host.IsEffectivelyVisible && !editor.IsEffectivelyVisible &&
                    host.Child is MarkdownBody { SourceText: source },
                    "the existing preview control renders the same owned file and revision");
                var body = (MarkdownBody)host.Child!;
                WaitFor(() => Matches("Plantur", firstTail) && Matches("Bali Curls", secondTail),
                    "both exact Latin-leading Arabic list rows render RTL with their existing bold Latin runs");
                Require(body.FlowDirection == FlowDirection.LeftToRight && workspace.ActiveInspectorFile?.FullPath == target &&
                    workspace.InspectorTextDraft == source && File.ReadAllBytes(target).SequenceEqual(targetBytes) &&
                    File.ReadAllBytes(decoy).SequenceEqual(decoyBytes) && writes == 0 &&
                    store.GetThread(thread.ThreadId) is { Turns.Count: 0 } && store.ReadComposerQueue().Count == 0,
                    "search-to-render composition preserves files, draft source, conversation and zero writes");
                Console.WriteLine("Files query RTL bridge accepted: one owned post-deadline Enter, existing edit/preview, exact mixed-script source and zero writes.");

                bool Matches(string label, string tail) => body.GetVisualDescendants().OfType<FindTextBlock>().Any(row =>
                    row.IsEffectivelyVisible && row.Bounds.Width > 0 && row.FlowDirection == FlowDirection.RightToLeft &&
                    row.Inlines is { } inlines && string.Concat(inlines.OfType<Run>().Select(run => run.Text)) == label + tail &&
                    inlines.OfType<Run>().Any(run => run.Text == label && run.FontWeight == FontWeight.SemiBold));

                void Enter()
                {
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { root.Delete(recursive: true); }

    }
}
