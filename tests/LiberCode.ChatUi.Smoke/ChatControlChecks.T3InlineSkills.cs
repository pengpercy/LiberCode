using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3NativeComposerInlineSkills()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-native-inline-skills-");
        try
        {
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("fixture", "Fixture", "Inline skill test", Selection);
            var vm = new MainWindowViewModel(engine);
            var project = vm.Projects.Single(project => project.Id == "fixture");
            vm.Projects[vm.Projects.IndexOf(project)] = new(project.Id, project.Name, "Local", directory.FullName);
            var provider = new ProviderInstanceInfo(Selection.InstanceId, Selection.Driver, "Offline capability fixture", "", true, true,
                [new ModelDescriptor(Selection.ModelId, "Offline", Selection.Driver, ["default"], "default")]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            using var live = new CancellationTokenSource();
            var runs = (Dictionary<string, CancellationTokenSource>)typeof(MainWindowViewModel)
                .GetField("_liveRuns", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(vm)!;
            runs[thread.ThreadId] = live;
            vm.ActiveThread = null;
            vm.ActiveThread = thread with { Status = ThreadStatus.Running };
            Require(vm.SelectedProvider?.InstanceId == provider.InstanceId && vm.SelectedModel?.Id == Selection.ModelId,
                "native fixture selects the app inventory's offline provider and model");
            var currentProvider = vm.SelectedProvider!;
            var resolveDirectory = typeof(MainWindowViewModel).GetMethod("ComposerDirectory", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var currentDirectory = (string)resolveDirectory.Invoke(vm, [vm.ActiveThread])!;
            Require(currentDirectory == directory.FullName, "fixture uses the selected local checkout");

            var first = new ProviderComposerAction("design", "First current descriptor", true, DisplayName: "Design");
            var duplicate = new ProviderComposerAction("design", "Do not show duplicate", true, DisplayName: "Other design");
            var pdf = new ProviderComposerAction("pdf:pdf", "Current PDF", true, DisplayName: "PDF");
            ProviderComposerAction[] searchActions =
            [
                first, duplicate, pdf,
                new("highfixci", "", false), new("gh-fix-ci", "", false),
                new("github-fix-ci", "", false), new("ghfixci", "", false),
                .. Enumerable.Range(0, 29).Reverse().Select(i => new ProviderComposerAction($"rank-{i:D2}", "", false)),
                new("rank", "", false)
            ];
            var capability = new ProviderComposerCapabilities(searchActions, null);
            typeof(MainWindowViewModel).GetField("_composerInventory", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(vm, (currentProvider, currentDirectory, DateTimeOffset.UtcNow.AddMinutes(5), Task.FromResult(capability)));
            vm.IsQueueExpanded = true;
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 930, Height = 660, Content = composer };
            window.Show();
            try
            {
                Pump(200);
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                Require(editor.Focus(), "focus the actual native composer");
                editor.Text = "Use $des";
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = editor.Text.Length;
                WaitFor(() => vm.ComposerSuggestions.Count > 0, $"native skill results returned from the fixture cache (state {vm.ComposerSuggestionStatus}, draft {vm.ComposerText})");
                Require(vm.IsComposerMenuOpen && vm.ComposerSuggestions is [var item] &&
                    item.Label == "Design" && item.InsertText == "$design" && item.Detail == first.Description,
                    "native completion shows the first currently scoped friendly skill identity but inserts canonical syntax: " +
                    string.Join(";", vm.ComposerSuggestions.Select(suggestion => $"{suggestion.Label}|{suggestion.InsertText}|{suggestion.Detail}")));
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                Pump(100);
                Require(vm.ComposerText == "Use $design " && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "accepting the suggestion only edits the draft, never installs or runs a skill");

                Search("/fix");
                Require(Place("/gh-fix-ci") < Place("/highfixci"),
                    "native slash menu ranks a command boundary before a generic contains hit");
                Search("/gfc");
                Require(Place("/ghfixci") < Place("/github-fix-ci"),
                    "native slash menu ranks the tighter fuzzy subsequence before the spread match");
                Search("/rank");
                Require(vm.ComposerSuggestions.Count == 25 && vm.ComposerSuggestions[0].InsertText == "/rank" &&
                    vm.ComposerSuggestions[^1].InsertText == "/rank-23" &&
                    engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "native slash menu keeps 25 highest-ranked commands without opening or dispatching one");

                int Place(string name)
                {
                    var index = vm.ComposerSuggestions.ToList().FindIndex(row => row.InsertText == name);
                    Require(index >= 0, $"native provider command {name} is visible in the result set");
                    return index;
                }

                void Search(string text)
                {
                    editor.Text = text;
                    editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = editor.Text.Length;
                    Pump(180);
                    WaitFor(() => vm.ComposerSuggestions.Count > 0, $"native provider query {text} returns cached candidates");
                }

                const string authored = "Use $design then $missing and $pdf:pdf, $pdf:pdf $design";
                editor.Text = authored;
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = editor.Text.Length;
                Pump(140);
                var enqueue = vm.SendPromptCommand.ExecuteAsync("queue");
                for (var i = 0; i < 30 && !enqueue.IsCompleted; i++) Pump(20);
                Require(enqueue.IsCompleted, "explicit offline Queue completed");
                enqueue.GetAwaiter().GetResult();
                Pump(240);
                const string preview = "Use Design then $missing and $pdf:pdf, PDF Design";
                Require(vm.QueuedPrompts is [var queued] && queued.Text == authored &&
                    composer.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == preview) &&
                    engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "actual existing queued preview recognizes only known skills while preserving authored input and doing no dispatch");
            }
            finally
            {
                window.Close();
                runs.Remove(thread.ThreadId);
            }
        }
        finally { directory.Delete(recursive: true); }
        Console.WriteLine("Composer inline skills: scoped native suggestion + canonical insertion + no-dispatch queue display.");
    }
}
