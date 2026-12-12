using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLargeMarkdown()
    {
        // Frozen T3 FilePreviewPanel.browser.test.tsx:650, full read after truncated Markdown preview.
        var fixture = Directory.CreateTempSubdirectory("libercode-inspector-long-md-");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var checkout = fixture.CreateSubdirectory("local-source").FullName;
            var path = Path.Combine(checkout, "tasks.md");
            const string first = "Keep the rest of this file";
            const string tail = "Past the first megabyte";
            var example = "> ```md\n" + string.Concat(Enumerable.Range(1, 96).Select(i => $"> - [ ] quoted example {i}\n")) + "> ```\n\n";
            var original = $"- [ ] {first}\n\n" + example +
                string.Concat(Enumerable.Repeat(new string('a', 120) + "\n\n", 8704)) + tail + "\n";
            File.WriteAllText(path, original);
            store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            store.WriteSetting("project.location:task-fixture", checkout);
            var conversation = store.CreateThread("task-fixture", "Fixture", "Checklist", Selection);
            workspace = new MainWindowViewModel(store) { ActiveThread = conversation };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var writes = 0;
            Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer =
                (_, _, _) => { writes++; return Task.FromResult(WorkspaceTextSaveOutcome.Unavailable); };
            typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(workspace, writer);
            var inspector = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 810, Height = 585, DataContext = workspace, Content = inspector };
            window.Show();
            workspace.OpenFileInRightPanelCommand.Execute(new InlineFileReference("tasks.md", path, null, "", ""));
            Await(() => workspace.InspectorFileText.Contains(first, StringComparison.Ordinal),
                "the ordinary native source read has finished");
            Require(!workspace.CanStartInspectorTextEdit && !workspace.InspectorFileText.Contains(tail, StringComparison.Ordinal),
                "the ordinary source is truncated and ineligible for editing");
            var toggle = inspector.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
            Require(toggle is { IsEffectivelyVisible: true, IsEnabled: true },
                "a truncated local Markdown file offers a bounded read-only preview");
            Click(window, toggle!);
            var scroll = inspector.FindControl<ScrollViewer>("InspectorReadOnlyMarkdownViewport")!;
            var rows = inspector.FindControl<ItemsControl>("InspectorReadOnlyMarkdownRows")!;
            CheckBox? TaskBox() => rows.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault(x => x.IsEffectivelyVisible);
            Await(() => TaskBox() is { IsChecked: false, IsEnabled: false } && scroll.IsEffectivelyVisible,
                "the loaded first task is a disabled checkbox");
            var box = TaskBox()!;
            Click(window, box);
            Pump(550);
            Require(box.IsChecked == false && !workspace.IsInspectorTextEditing && writes == 0 && File.ReadAllText(path) == original,
                "clicking the task cannot optimistically flip it or save the truncated document");
            Require(rows.ItemsPanelRoot is VirtualizingStackPanel && rows.ItemCount > 100 &&
                rows.GetVisualDescendants().OfType<MarkdownBody>().Count() < 20, "large files mount only nearby blocks");
            rows.ScrollIntoView(2);
            Await(() => rows.ContainerFromIndex(2) is Control section &&
                section.GetVisualDescendants().OfType<SelectableTextBlock>().Any(label =>
                    label.IsEffectivelyVisible && label.Text?.Contains("> - [ ] quoted example 33", StringComparison.Ordinal) == true &&
                    label.TranslatePoint(default, scroll) is { } point && point.Y < scroll.Viewport.Height &&
                    point.Y + label.Bounds.Height > 0) && !section.GetVisualDescendants().OfType<CheckBox>().Any(),
                "a virtualized continuation of a quoted code fence stays literal, not another task");
            rows.ScrollIntoView(rows.ItemCount - 1);
            Pump(220);
            scroll.ScrollToEnd();
            Await(() => rows.GetVisualDescendants().OfType<FindTextBlock>().Any(text =>
                text.IsEffectivelyVisible && text.Inlines?.Text == tail && text.Bounds.Height > 0 &&
                text.TranslatePoint(default, scroll) is { } point && point.Y >= -1 && point.Y < scroll.Viewport.Height),
                "the rendered tail beyond one megabyte scrolls into the actual viewport");

            Click(window, toggle!);
            Require(!scroll.IsEffectivelyVisible && rows.ItemsSource is null, "source mode releases the full document");
            var next = Path.Combine(checkout, "next.md");
            File.WriteAllText(next, "- [ ] Other file\n");
            var pending = typeof(RightPanelTabs).GetField("_readingLargeMarkdown", hidden)!;
            CancellationToken read = default;
            // The headless backend queues pointer input. Observe the real routed
            // click after its XAML handler, before the async read can publish.
            void SwitchDuringClick(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
            {
                toggle!.Click -= SwitchDuringClick;
                if (pending.GetValue(inspector) is not CancellationTokenSource request) return;
                read = request.Token;
                workspace.OpenFileInRightPanelCommand.Execute(new InlineFileReference("next.md", next, null, "", ""));
            }
            toggle!.Click += SwitchDuringClick;
            Click(window, toggle);
            Await(() => read.CanBeCanceled, "the switch happens during a live preview request");
            Await(() => workspace.InspectorFileText.Contains("Other file", StringComparison.Ordinal) &&
                workspace.CanStartInspectorTextEdit, "a complete small file still offers editing");
            Pump(550);
            Require(read.IsCancellationRequested && rows.ItemsSource is null && !scroll.IsEffectivelyVisible &&
                !toggle!.IsEffectivelyVisible && writes == 0 && File.ReadAllText(path) == original,
                "a late full read cannot replace a different file or arm its tasks");
            workspace.OpenFileInRightPanelCommand.Execute(new InlineFileReference("tasks.md", path, null, "", ""));
            Await(() => workspace.InspectorFileText.Contains(first, StringComparison.Ordinal) && toggle!.IsEffectivelyVisible,
                "a fresh visit offers the same read-only preview");
            File.WriteAllText(path, original + "other revision");
            Click(window, toggle!);
            Await(() => scroll.IsEffectivelyVisible && pending.GetValue(inspector) is null,
                "the guarded disk read has completed");
            Require(rows.ItemsSource is null && !workspace.CanStartInspectorTextEdit && writes == 0 &&
                File.ReadAllText(path) == original + "other revision",
                "a truncated preview cannot apply a later file version");
            var oversized = Path.Combine(checkout, "oversized.markdown");
            File.WriteAllText(oversized, "Beyond budget\n" + new string('b', 2 * 1024 * 1024));
            workspace.OpenFileInRightPanelCommand.Execute(new InlineFileReference("oversized.markdown", oversized, null, "", ""));
            Await(() => workspace.InspectorFileText.Contains("Beyond budget", StringComparison.Ordinal), "the oversized source is sampled");
            Require(!toggle!.IsEffectivelyVisible && !workspace.CanStartInspectorTextEdit && writes == 0,
                "a file beyond the hard limit exposes neither full preview nor editing");
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            store?.Dispose();
            fixture.Delete(recursive: true);
        }

        static void Await(Func<bool> ready, string reason)
        {
            for (var tick = 0; tick < 150 && !ready(); tick++) Pump(20);
            Require(ready(), reason);
        }
    }
}
