using System.Reflection;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAutoLargeMarkdown(bool settingsGesture = false)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string setting = "desktop.files.auto-render-large-markdown";
        const string project = "native-auto-markdown-fixture";
        const string draft = "Unsent user draft";
        const string firstLabel = "Keep initial checklist";
        const string firstTail = "Past the first megabyte on initial document";
        const string targetLabel = "Keep the rest of this file";
        const string targetTail = "Past the first megabyte";
        var root = Directory.CreateTempSubdirectory("lc-auto-large-markdown-");
        try
        {
            var checkout = root.CreateSubdirectory("checkout");
            var first = Make("01-initial.md", firstLabel, firstTail);
            var target = Make("02-tasks.md", targetLabel, targetTail);
            var tooLarge = Path.Combine(checkout.FullName, "03-beyond-bound.md");
            File.WriteAllText(tooLarge, "Oversize source remains bounded\n" + new string('x', ReadOnlyMarkdownPreview.MaximumBytes));
            var firstDigest = Hash(first);
            var targetDigest = Hash(target);
            var oversizedDigest = Hash(tooLarge);
            Require(new FileInfo(target).Length is > 1024 * 1024 and <= ReadOnlyMarkdownPreview.MaximumBytes &&
                new FileInfo(tooLarge).Length > ReadOnlyMarkdownPreview.MaximumBytes,
                "real local files straddle the complete preview hard ceiling and the sampled source limit");

            var database = Path.Combine(root.FullName, "desktop.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("project.location:" + project, checkout.FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            if (!settingsGesture) store.WriteSetting(setting, "true");
            var thread = store.CreateThread(project, "Fixture", "Local Markdown preview", Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
            var writes = 0;
            Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer =
                (_, _, _) => { writes++; return Task.FromResult(WorkspaceTextSaveOutcome.Unavailable); };
            typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(vm, writer);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var panel = new RightPanelTabs { DataContext = vm };
            var reference = new InlineFileChip { File = new InlineFileReference("02-tasks.md", target, "L1", "", "") };
            var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { reference, panel } };
            Grid.SetRow(panel, 1);
            var window = new Window { Width = 850, Height = 660, Content = layout, DataContext = vm };
            window.Show();
            window.Activate();
            try
            {
                vm.SelectInspectorTabCommand.Execute("Files");
                var tree = panel.FindControl<ItemsControl>("InspectorFileTreeRows")!;
                var eye = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
                var source = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
                var sections = panel.FindControl<ItemsControl>("InspectorReadOnlyMarkdownRows")!;
                var full = panel.FindControl<ScrollViewer>("InspectorReadOnlyMarkdownViewport")!;
                WaitFor(() => TreeButton(target) is not null && TreeButton(tooLarge) is not null,
                    "actual mounted Files tree exposes the exact local Markdown fixtures");
                if (settingsGesture)
                {
                    OpenTree(first);
                    CheckOwner(first, firstLabel, firstTail);
                    Require(store.ReadSetting(setting) is null && source.IsEffectivelyVisible &&
                        !full.IsEffectivelyVisible && sections.ItemsSource is null,
                        "fresh default-off preference leaves an ordinary truncated file in native source mode");
                    Back();
                    ToggleInSettings(vm.Settings, "true", expectedInitial: false);
                    using var restored = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                    Require(restored.ReadSetting(setting) == "true",
                        "the actual Appearance control persists the explicit preference in an independent SQLite connection");
                    var peer = new MainWindowViewModel(restored);
                    typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(peer.Settings, null);
                    try { ToggleInSettings(peer.Settings, null, expectedInitial: true); }
                    finally { typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(peer, null); }
                    window.Activate();
                }

                OpenTree(target);
                CheckOwner(target, targetLabel, targetTail);
                Require(store.ReadSetting(setting) == "true" && vm.ComposerText == draft &&
                    new FileInfo(target).Length > 1024 * 1024 && writes == 0,
                    "actual Files row opened the exact bounded local target; explicit render preference and original draft are retained");
                Console.WriteLine("Native automatic Markdown preflight: mounted Files opened the exact genuinely truncated source with the explicit opt-in and no editor.");
                WaitFor(() => EyeAutoOpened() && sections.ItemsSource is not null && sections.ItemCount > 100,
                    "W1058 red: the opted-in ordinary local truncated Markdown must load the full read-only document without clicking its eye.");
                var task = sections.GetVisualDescendants().OfType<CheckBox>().Single(box => box.IsEffectivelyVisible);
                Require(task is { IsEnabled: false, IsChecked: false } && !vm.IsInspectorTextEditing,
                    "the actual mounted task control in the automatic full preview is disabled and unchecked");
                CheckTail(targetTail);
                Require(Hash(target) == targetDigest && writes == 0,
                    "bounded read-only rendering leaves exact original bytes and never calls the editor writer");

                Click(window, eye);
                WaitFor(() => source.IsEffectivelyVisible && !full.IsEffectivelyVisible && sections.ItemsSource is null,
                    "manual eye off releases only this visit's rendered preview without disabling the durable preference");
                Pump(170);
                Require(!EyeAutoOpened() && store.ReadSetting(setting) == "true",
                    "a same-file manual source override cannot be silently reversed by later layout notices");

                Back();
                WaitFor(() => reference.Content is Button { IsEffectivelyVisible: true }, "same workspace has a mounted targeted line citation");
                Click(window, (Button)reference.Content!);
                WaitFor(() => vm.ActiveInspectorFile is { LineRange: "L1" } file && file.FullPath == target &&
                    vm.InspectorFileLines.Any(line => line is { Number: 1, IsTarget: true }) &&
                    source.IsEffectivelyVisible && source.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                        line.IsEffectivelyVisible && line.DataContext is InspectorFileLine { Number: 1, IsTarget: true } &&
                        line.TranslatePoint(default, source) is { } position && position.Y < source.Viewport.Height &&
                        position.Y + line.Bounds.Height > 0), "targeted source-line citation opens the same actual selection in native source mode");
                Pump(150);
                Require(!EyeAutoOpened() && sections.ItemsSource is null && writes == 0,
                    "the explicit source line wins over a persisted automatic render setting");

                Back();
                OpenTree(tooLarge);
                WaitFor(() => vm.ActiveInspectorFile?.FullPath == tooLarge &&
                    vm.InspectorFileText.Contains("Oversize source remains bounded", StringComparison.Ordinal) &&
                    source.IsEffectivelyVisible, "an over-ceiling Markdown source still opens its bounded sampled view");
                Require(!eye.IsEffectivelyVisible && !EyeAutoOpened() && sections.ItemsSource is null && !vm.CanStartInspectorTextEdit,
                    "the hard limit exposes neither automatic full rendering nor a writable truncated file");

                Back();
                OpenTree(first);
                CheckOwner(first, firstLabel, firstTail);
                WaitFor(() => EyeAutoOpened() && sections.ItemsSource is not null && sections.ItemCount > 100,
                    "a different ordinary file ignores the old source override and renders its own full preview");
                CheckTail(firstTail);
                Require(Hash(first) == firstDigest && Hash(target) == targetDigest && Hash(tooLarge) == oversizedDigest &&
                    writes == 0 && store.ReadComposerDraft(thread.ThreadId) == draft &&
                    store.ReadComposerQueue().Count == 0 && store.GetThread(thread.ThreadId)?.Turns.Count == 0,
                    "automatic rendering, source override and routing leave all original bytes, draft and conversation state untouched");
                Console.WriteLine("Native automatic Markdown: exact opted-in tail and disabled task, manual off, targeted source and hard limit preserved.");

                bool EyeAutoOpened() => eye.IsChecked == true && full.IsEffectivelyVisible && !source.IsEffectivelyVisible;
                Button? TreeButton(string path) => tree.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.IsEffectivelyVisible && b.DataContext is FileTreeNode { IsDirectory: false } node &&
                    node.FullPath == path && ReferenceEquals(b.Command, vm.ActivateFileTreeNodeCommand));
                void OpenTree(string path)
                {
                    WaitFor(() => TreeButton(path) is not null, "the exact intended local Files row is mounted and visible");
                    Click(window, TreeButton(path)!);
                }
                void Back()
                {
                    var back = panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.BackToInspectorFileTreeCommand));
                    Click(window, back);
                    WaitFor(() => !vm.IsFileViewerVisible && tree.IsEffectivelyVisible,
                        "the actual native Back to Files button returns to the mounted file tree");
                }
                void CheckOwner(string file, string head, string tail)
                {
                    WaitFor(() => vm.ActiveInspectorFile?.FullPath == file && vm.InspectorFileText.Contains(head, StringComparison.Ordinal) &&
                        eye.IsEffectivelyVisible, "the genuine file owner has loaded a bounded Markdown sample and exposes the existing eye");
                    Require(!vm.InspectorFileText.Contains(tail, StringComparison.Ordinal) && !vm.CanStartInspectorTextEdit &&
                        !vm.IsInspectorTextEditing, "ordinary source sampling really was truncated and cannot be edited");
                }
                void CheckTail(string tail)
                {
                    sections.ScrollIntoView(sections.ItemCount - 1);
                    Pump(220);
                    full.ScrollToEnd();
                    WaitFor(() => sections.GetVisualDescendants().OfType<FindTextBlock>().Any(text =>
                        text.IsEffectivelyVisible && text.Inlines?.Text == tail && text.Bounds.Height > 0 &&
                        text.TranslatePoint(default, full) is { } point && point.Y >= -1 && point.Y < full.Viewport.Height),
                        "the exact document's real tail beyond one MiB is mounted inside the native preview viewport");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            string Make(string name, string title, string tail)
            {
                var path = Path.Combine(checkout.FullName, name);
                File.WriteAllText(path, $"- [ ] {title}\n\n" +
                    string.Concat(Enumerable.Repeat(new string('a', 120) + "\n\n", 8704)) + tail + "\n");
                return path;
            }

            static void ToggleInSettings(SettingsViewModel preferences, string? expected, bool expectedInitial)
            {
                var settings = new SettingsWindow { DataContext = preferences, Width = 900, Height = 760 };
                settings.Show();
                settings.Activate();
                try
                {
                    preferences.OpenPage("Appearance");
                    ToggleButton? Named() => settings.GetVisualDescendants().OfType<ToggleButton>().SingleOrDefault(control =>
                        control.Name == "AutoRenderLargeMarkdownToggle" && control.IsEffectivelyVisible);
                    WaitFor(() => Named() is not null, "actual native Appearance shows its specific file preview preference");
                    var toggle = Named()!;
                    Require(toggle.IsChecked == expectedInitial, "actual native control reflects its independently loaded preference");
                    if (expected is not null)
                    {
                        toggle.BringIntoView();
                        Pump(100);
                        Click(settings, toggle);
                        WaitFor(() => toggle.IsChecked == true, "actual native Settings pointer updates the preference");
                    }
                }
                finally { settings.Close(); }
            }

            static string Hash(string path)
            {
                using var stream = File.OpenRead(path);
                return Convert.ToHexString(SHA256.HashData(stream));
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
