using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteScratchThread()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var root = Directory.CreateTempSubdirectory("palette-scratch-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "desktop.db"));
            store.WriteSetting("project.location:product", root.CreateSubdirectory("product").FullName);
            var origin = store.CreateThread("product", "Product", "Existing conversation", Selection);
            store.WriteComposerDraft(origin.ThreadId, "Thread draft");
            store.WriteProjectComposerDraft("product", "Project draft", null);
            var vm = new MainWindowViewModel(store) { ActiveThread = origin };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var main = new MainWindow { Width = 1200, Height = 800, DataContext = vm };
            try
            {
                main.Show();
                Pump(200);
                var composer = main.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                vm.OpenCommandPaletteCommand.Execute(null);
                Pump(150);
                var palette = (Window)typeof(MainWindow).GetField("_commandPalette", hidden)!.GetValue(main)!;
                var search = palette.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                var results = palette.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "PaletteResults");
                search.Focus();
                search.Text = ">without project";
                Pump(180);
                var items = results.Items.Cast<object>().ToArray();
                var index = Array.FindIndex(items, item => item.GetType().GetProperty("Label")!.GetValue(item) as string
                    is "新建无项目会话" or "New conversation without a project");
                Require(index >= 0, "Palette offers a distinct no-project entry from an existing conversation.");
                results.SelectedIndex = index;
                palette.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                WaitFor(() => !palette.IsVisible && vm.IsScratchDraft && input.IsFocused, "Palette opens the independent scratch composer.");
                Require(vm.ActiveThread is null && vm.ComposerText.Length == 0 &&
                    store.ReadComposerDraft(origin.ThreadId) == "Thread draft" &&
                    store.ReadProjectComposerDraft("product")?.Body == "Project draft",
                    "Palette does not move the active conversation or named project text into scratch.");
                vm.ComposerText = "Scratch draft";
                var project = vm.Projects.Single(item => item.Id == "product");
                var open = typeof(MainWindowViewModel).GetMethod("OpenConversationStartForAsync", hidden)!;
                var opened = (Task<bool>)open.Invoke(vm, [project, true, null, false])!;
                WaitFor(() => opened.IsCompleted && vm.IsNamedProjectDraft, "Named project draft can be reopened.");
                Require(vm.ComposerText == "Project draft", "The named project draft is unchanged.");
                var exact = RawInputModifiers.Alt | (OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
                Press(exact | RawInputModifiers.Shift);
                Require(vm.IsNamedProjectDraft && vm.ComposerText == "Project draft", "Extra Shift does not match the shortcut.");
                var grid = main.FindControl<Grid>("PaneGrid")!;
                var terminal = new LiberCode.Controls.TerminalCanvas { Width = 60, Height = 40 };
                grid.Children.Add(terminal);
                Pump(120);
                Require(terminal.Focus() && terminal.IsFocused, "Inert mounted terminal owns the keyboard.");
                Press(exact);
                Require(vm.IsNamedProjectDraft && vm.ComposerText == "Project draft", "Terminal focus keeps the chord local.");
                grid.Children.Remove(terminal);
                input.Focus();
                Press(exact);
                WaitFor(() => vm.IsScratchDraft && input.IsFocused, "Exact shortcut opens independent scratch.");
                Require(vm.ComposerText == "Scratch draft" && store.ReadProjectComposerDraft("product")?.Body == "Project draft" &&
                    store.ListThreads().Count == 1 && store.ListThreads().Single().Turns.Count == 0,
                    "Shortcut preserves separate drafts and creates or sends no conversation.");
                // Frozen 04ce48b87b909ce1: "No project" is presentation,
                // not a project keyword for an otherwise unrelated scratch title.
                const string scratchTitle = "Quick investigation";
                var scratchProject = vm.DraftProject!;
                Require(scratchProject.Name is "无项目" or "No project",
                    "the previously opened real reserved scratch project has its current localized display label");
                var scratch = store.CreateThread(scratchProject.Id, scratchProject.Name, scratchTitle, Selection);
                vm.Threads.Insert(0, scratch);
                var pseudoProjectTerm = new ThreadSearchQuery(scratch.ProjectName);
                Require(pseudoProjectTerm.ScorePaletteTerm(scratch.ProjectName) >= 0 &&
                    pseudoProjectTerm.ScorePaletteTerm(scratch.Title) < 0 &&
                    new ThreadSearchQuery(origin.ProjectName).ScorePaletteTerm(origin.Title) < 0,
                    "the real stored localized keyword would have matched the old scratch metadata, not its title; the named control is metadata-only");

                vm.OpenCommandPaletteCommand.Execute(null);
                WaitFor(() => typeof(MainWindow).GetField("_commandPalette", hidden)!.GetValue(main) is Window { IsVisible: true },
                    "the existing mounted command palette reopens on the real workspace catalogue");
                palette = (Window)typeof(MainWindow).GetField("_commandPalette", hidden)!.GetValue(main)!;
                search = palette.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                results = palette.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "PaletteResults");
                WaitFor(() => search.IsFocused && string.IsNullOrEmpty(search.Text), "the native palette owns a fresh focused input");
                Search(scratch.ProjectName);
                Require(!HasThread(scratch.ThreadId),
                    $"native scratch keyword semantic red: localized presentation label {scratch.ProjectName} must not find Quick investigation");
                Search(scratchTitle);
                Require(HasThread(scratch.ThreadId) && !HasThread(origin.ThreadId),
                    "the exact scratch title remains directly searchable by its durable conversation ID");
                Search(origin.ProjectName);
                Require(HasThread(origin.ThreadId) && !HasThread(scratch.ThreadId),
                    "the legitimate named-project metadata still finds its own conversation and not the scratch row");
                palette.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                WaitFor(() => !palette.IsVisible && vm.IsScratchDraft && vm.ComposerText == "Scratch draft",
                    "the actual searches do not activate a result or modify the scratch draft");
                Require(store.ListThreads().Count == 2 && store.ListThreads().All(thread => thread.Turns.Count == 0) &&
                    store.ReadProjectComposerDraft("product")?.Body == "Project draft",
                    "checking search metadata leaves both real saved conversations, other draft and history unchanged");
                Console.WriteLine("Scratch palette: distinct opening shortcut, separate drafts, localized pseudo-project keyword excluded.");

                bool HasThread(string id) => results.Items.Cast<object>().Any(item =>
                    item.GetType().GetProperty("ThreadId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        ?.GetValue(item) as string == id);

                void Search(string text)
                {
                    var rendered = palette.GetType().GetField("_renderedQuery", hidden)!;
                    var messageSearch = palette.GetType().GetField("_messageSearch", hidden)!;
                    Require(search.IsFocused, "real native text input owns this scratch query");
                    search.SelectAll();
                    palette.KeyTextInput(text);
                    WaitFor(() => search.Text == text && Equals(rendered.GetValue(palette), text) && messageSearch.GetValue(palette) is null,
                        "the ordinary palette and optional body scan have settled the exact native query");
                }

                void Press(RawInputModifiers modifiers)
                {
                    main.KeyPress(Key.N, modifiers, PhysicalKey.N, null);
                    main.KeyRelease(Key.N, modifiers, PhysicalKey.N, null);
                    Pump(130);
                }
            }
            finally
            {
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
