using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // queries.filesystem.test.ts:102-116. Exercise the actual composer, path inventory and keyboard.
    internal static void NativeComposerPathSearch()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-composer-path-search-");
        try
        {
            var cwd = temp.CreateSubdirectory("first").FullName;
            var other = temp.CreateSubdirectory("second").FullName;
            var paths = Enumerable.Range(0, 81).Select(i => $"src-{i:D3}.ts").ToArray();
            foreach (var path in paths) File.WriteAllText(Path.Combine(cwd, path), "unread fixture");
            File.WriteAllText(Path.Combine(other, "src-other.ts"), "different checkout");
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("fixture", "Fixture", "Path search", Selection);
            var vm = new MainWindowViewModel(engine, staticPreview: true);
            var index = vm.Projects.IndexOf(vm.Projects.Single(p => p.Id == "fixture"));
            vm.Projects[index] = new("fixture", "Fixture", "local", cwd);
            vm.ActiveThread = thread;
            var composer = new Composer { DataContext = vm, VerticalAlignment = VerticalAlignment.Bottom };
            var window = new Window { Width = 900, Height = 630, Content = composer };
            try
            {
                window.Show();
                Pump(130);
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var rows = composer.FindControl<ItemsControl>("SuggestionRows")!;
                Draft("See @src");
                WaitFor(() => vm.IsComposerMenuOpen && vm.ComposerSuggestions.Count > 0 &&
                    rows.ContainerFromIndex(0) is { IsEffectivelyVisible: true, Bounds.Height: > 0 },
                    "the visible path menu has completed its first local lookup");
                Require(vm.ComposerSuggestions.Select(row => row.Detail).SequenceEqual(paths.Take(80)),
                    "the local @src menu keeps exactly the first 80 matches in native order");
                Require(rows.ItemsPanelRoot is VirtualizingStackPanel && rows.ItemCount == 80 &&
                    rows.ContainerFromIndex(79) is null && vm.ComposerSuggestions[0].IsSelected,
                    "the last result is initially outside the virtualized viewport");
                var viewport = rows.GetVisualAncestors().OfType<ScrollViewer>().First();
                Press(Key.Up, PhysicalKey.ArrowUp);
                WaitFor(() => rows.ContainerFromIndex(79) is { IsArrangeValid: true, Bounds.Height: > 0 } row &&
                    ReferenceEquals(row.DataContext, vm.ComposerSuggestions[79]) &&
                    row.TranslatePoint(default, viewport) is { } point &&
                    point.Y < viewport.Viewport.Height && point.Y + row.Bounds.Height > 0 &&
                    vm.ComposerSuggestions[79].IsSelected && rows.GetRealizedContainers().Count() < 80,
                    "Up wraps to the 80th match and scrolls it into view without mounting the whole list");
                Press(Key.Tab, PhysicalKey.Tab);
                const string inserted = "See [src-079.ts](src-079.ts) ";
                WaitFor(() => !vm.IsComposerMenuOpen && input.IsFocused && input.Text == inserted + " now" &&
                    vm.ComposerText == input.Text && input.CaretIndex == inserted.Length,
                    "Tab inserts only the reached link and keeps both original spaces, suffix and caret");

                Draft("Review @src-079");
                WaitFor(() => vm.ComposerSuggestions is [{ Detail: "src-079.ts", IsSelected: true }],
                    "a new query is scoped to the first checkout");
                // The same editor, thread and query can survive a project checkout replacement.
                vm.Projects[index] = new("fixture", "Fixture", "local", other);
                Press(Key.Tab, PhysicalKey.Tab);
                Require(vm.ComposerText == "Review @src-079  now" && !vm.IsComposerMenuOpen,
                    "an old suggestion cannot enter the draft after a checkout replacement");
                Draft("Check @src");
                WaitFor(() => vm.ComposerSuggestions is [{ Detail: "src-other.ts", IsSelected: true }],
                    "the new checkout gets only its own results");
                Press(Key.Tab, PhysicalKey.Tab);
                Require(vm.ComposerText == "Check [src-other.ts](src-other.ts)  now" &&
                    vm.Attachments.Count == 0 && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "a fresh selection changes only the unsent draft");
                Console.WriteLine("Native composer path search: 80 virtualized results, keyboard insertion and checkout ownership preserved.");

                void Draft(string prefix)
                {
                    Require(input.Focus(), "focus the real composer input");
                    input.Text = prefix + "  now";
                    input.CaretIndex = input.SelectionStart = input.SelectionEnd = prefix.Length;
                }

                void Press(Key key, PhysicalKey physical)
                {
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                    Pump(85);
                }
            }
            finally { window.Close(); }
        }
        finally { temp.Delete(recursive: true); }
    }
}
