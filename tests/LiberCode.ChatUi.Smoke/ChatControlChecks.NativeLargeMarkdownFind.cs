using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLargeMarkdownFind()
    {
        // Frozen RenderedMarkdownFind.logic.test.ts:28. This native mode searches
        // retained Markdown *source*, not inferred rendered text in unmounted rows.
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("local").FullName;
        var path = Path.Combine(checkout, "large.md");
        const string near = "**Needle** near";
        const string far = "**Needle** far";
        // Vary the height aggressively. Neither match is a convenient endpoint.
        var block = new string('x', 4120) + "\n\n" + string.Concat(Enumerable.Repeat("short line\n\n", 16));
        var original = string.Concat(Enumerable.Repeat(block, 30)) + near + "\n\n" +
            string.Concat(Enumerable.Repeat(block, 246)) + far + "\n\n" + string.Concat(Enumerable.Repeat(block, 19));
        File.WriteAllText(path, original);
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("project.location:large-find", checkout);
        var conversation = store.CreateThread("large-find", "Fixture", "Read-only source", Selection);
        var workspace = new MainWindowViewModel(store) { ActiveThread = conversation };
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        var writes = 0;
        Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer = (_, _, _) =>
        {
            Interlocked.Increment(ref writes);
            return Task.FromResult(WorkspaceTextSaveOutcome.Unavailable);
        };
        typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(workspace, writer);
        var window = new MainWindow { Width = 1360, Height = 760, DataContext = workspace };
        window.Show();
        try
        {
            workspace.OpenFileInRightPanelCommand.Execute(new InlineFileReference("large.md", path, null, "", ""));
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var toggle = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
            var viewport = panel.FindControl<ScrollViewer>("InspectorReadOnlyMarkdownViewport")!;
            var rows = panel.FindControl<ItemsControl>("InspectorReadOnlyMarkdownRows")!;
            Await(() => toggle.IsEffectivelyVisible && !workspace.CanStartInspectorTextEdit,
                "the ordinary truncated source offers a read-only Markdown preview");
            workspace.IsRightPanelMaximized = true;
            Pump(400);
            Click(window, toggle);
            Await(() => rows.ItemsPanelRoot is VirtualizingStackPanel && rows.ItemCount > 100 &&
                viewport.IsEffectivelyVisible && viewport.Viewport.Width > 700, "a wide virtualized preview has loaded");
            var sections = (IReadOnlyList<ReadOnlyMarkdownPreview>)rows.ItemsSource!;
            var first = Enumerable.Range(0, sections.Count).Single(i => sections[i].Source.Contains(near, StringComparison.Ordinal));
            var last = Enumerable.Range(0, sections.Count).Single(i => sections[i].Source.Contains(far, StringComparison.Ordinal));
            Require(original.IndexOf(far, StringComparison.Ordinal) > 1024 * 1024 &&
                rows.ContainerFromIndex(last) is null && viewport.Focus(), "the far hit is not mounted before Find");
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Press(Key.F, PhysicalKey.F, "f", mod);
            var query = panel.FindControl<TextBox>("InspectorMarkdownSourceFind")!;
            Require(query is { IsFocused: true, IsEffectivelyVisible: true } && !workspace.IsThreadFindOpen,
                $"Large Markdown source Find: focused={query?.IsFocused == true}, preview={viewport.IsEffectivelyVisible}");
            var counter = panel.FindControl<TextBlock>("InspectorMarkdownSourceCount")!;
            var snippet = panel.FindControl<TextBlock>("InspectorMarkdownSourceSnippet")!;
            window.KeyTextInput("**needle**");
            Check(first, near, "1/2");
            Step();
            Check(last, far, "2/2");
            var wide = viewport.Viewport.Width;
            workspace.IsRightPanelMaximized = false;
            Drive(480);
            Require(viewport.Viewport.Width < wide - 100, "the owning viewport narrowed and rewrapped the sections");
            Check(last, far, "2/2");

            // Explicitly evict the match. Counting and layout must not steal scroll back.
            viewport.ScrollToHome();
            Await(() => viewport.Offset.Y < 1 && rows.ContainerFromIndex(last) is null, "the far result really left the visual tree");
            Drive(320);
            Require(viewport.Offset.Y < 1 && rows.ContainerFromIndex(last) is null && counter.Text == "2/2" &&
                snippet.Text?.Contains(far, StringComparison.Ordinal) == true, "a non-mounted hit keeps its identity without snapping back");
            Step();
            Check(first, near, "1/2");
            Step(back: true);
            Check(last, far, "2/2");
            Step();
            Check(first, near, "1/2");

            query!.SelectAll();
            window.KeyTextInput("missing-hit");
            Await(() => counter.Text == "0/0" && string.IsNullOrEmpty(snippet.Text), "no stale snippet after a query change");
            Press(Key.Escape, PhysicalKey.Escape, "\u001b", RawInputModifiers.None);
            Require(!query.IsEffectivelyVisible && viewport.IsEffectivelyVisible, "Escape closes Find only");
            Require(viewport.Focus(), "the retained preview still takes focus");
            Press(Key.F, PhysicalKey.F, "f", mod);
            window.KeyTextInput("**needle**");
            Await(() => counter.Text == "1/2", "the same retained source can be searched again");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            var other = Path.Combine(checkout, "next.md");
            File.WriteAllText(other, "Other source\n");
            workspace.OpenFileInRightPanelCommand.Execute(new InlineFileReference("next.md", other, null, "", ""));
            Await(() => workspace.InspectorFileText.Contains("Other source", StringComparison.Ordinal), "the next file replaced the preview");
            Drive(500);
            Require(rows.ItemsSource is null && !query.IsEffectivelyVisible && string.IsNullOrEmpty(query.Text) &&
                string.IsNullOrEmpty(snippet.Text) && !workspace.IsInspectorTextEditing && writes == 0 &&
                File.ReadAllText(path) == original && store.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                "no delayed reveal, save, edit, or send after the file switch");
            Console.WriteLine("Large Markdown source Find: 2 hits; narrow reflow, eviction, both wraps, switch; no writes.");

            void Check(int index, string marker, string label)
            {
                bool Visible() => rows.ContainerFromIndex(index) is { IsArrangeValid: true } section &&
                    ReferenceEquals(section.DataContext, sections[index]) && section.Bounds.Height > 0 &&
                    section.TranslatePoint(default, viewport) is { } point && point.Y < viewport.Viewport.Height &&
                    point.Y + section.Bounds.Height > 0;
                Await(() => counter.Text == label && snippet.Text?.Contains(marker, StringComparison.Ordinal) == true &&
                    Visible(), $"source hit {label} reveals the exact section {index} and matching Markdown snippet");
                Drive(360);
                Require(Visible() && query!.IsFocused && rows.GetRealizedContainers().Count() < 50 &&
                    ReferenceEquals(rows.ItemsSource, sections), $"source hit {label} remains visible and virtualized after layout");
            }

            void Step(bool back = false) =>
                Press(Key.Enter, PhysicalKey.Enter, "\r", back ? RawInputModifiers.Shift : RawInputModifiers.None);
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
        }

        void Press(Key key, PhysicalKey physical, string symbol, RawInputModifiers modifiers)
        {
            window.KeyPress(key, modifiers, physical, symbol);
            window.KeyRelease(key, modifiers, physical, symbol);
            Pump(85);
        }

        static void Await(Func<bool> ready, string reason)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && elapsed.Elapsed < TimeSpan.FromSeconds(5)) Drive(45);
            Require(ready(), reason);
        }

        static void Drive(int milliseconds)
        {
            // Headless rendering alone cannot advance DispatcherTimer.RunOnce.
            // Interleave fresh dispatcher loops with real layout/render ticks.
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                Pump(8);
                using var expiry = new CancellationTokenSource(TimeSpan.FromMilliseconds(35));
                Avalonia.Threading.Dispatcher.UIThread.MainLoop(expiry.Token);
                Pump(8);
            } while (elapsed.ElapsedMilliseconds < milliseconds);
        }
    }
}
