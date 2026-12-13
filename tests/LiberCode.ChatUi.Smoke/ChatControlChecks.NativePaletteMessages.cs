using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteMessages()
    {
        // Frozen paletteSearch.test.ts:506. A single real question outranks
        // a more recent assistant repeating the same word in two answers.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("lc-palette-messages-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "palette.db"));
            foreach (var id in new[] { "alpha", "other" })
                store.WriteSetting("project.location:" + id, root.CreateSubdirectory(id).FullName);
            var home = store.CreateThread("alpha", "Local", "Home", Selection);
            var titled = store.CreateThread("alpha", "Local", "Skyplover notes", Selection);
            store.AppendTurn(titled.ThreadId, "Skyplover in the title too", "", Selection);
            var asked = store.CreateThread("alpha", "Local", "Search notes", Selection);
            var question = store.AppendTurn(asked.ThreadId, "Review skyplover before launch", "Checked", Selection);
            store.AppendTurn(asked.ThreadId, "Later unrelated turn", "OK", Selection);
            var chatty = store.CreateThread("alpha", "Local", "Codebase tour", Selection);
            store.AppendTurn(chatty.ThreadId, "First reply?", "Check skyplover output", Selection);
            store.AppendTurn(chatty.ThreadId, "Second reply?", "See skyplover again", Selection);
            var archived = store.CreateThread("alpha", "Local", "Hidden", Selection);
            store.AppendTurn(archived.ThreadId, "Another skyplover", "", Selection);
            store.WriteThreadUiStates([new(archived.ThreadId, new(false, false, true, null, true, null, null, null))]);
            var outside = store.CreateThread("other", "Other", "Outside", Selection);
            store.AppendTurn(outside.ThreadId, "Another skyplover", "", Selection);
            var vm = new MainWindowViewModel(store);
            vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == home.ThreadId);
            vm.ToggleProjectFilter(home);
            var main = new MainWindow { Width = 1100, Height = 740, DataContext = vm };
            main.Show();
            try
            {
                Pump(140);
                var saved = History();
                var picks = store.ReadSetting("palette.thread-picks.v1");
                vm.OpenCommandPaletteCommand.Execute(null);
                var field = typeof(MainWindow).GetField("_commandPalette", hidden)!;
                WaitFor(() => field.GetValue(main) is Window { IsVisible: true }, "the native palette opened");
                var palette = (Window)field.GetValue(main)!;
                var input = palette.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PaletteSearchBox");
                var results = palette.GetVisualDescendants().OfType<ListBox>().Single(t => t.Name == "PaletteResults");
                Pump(120);
                input.Focus();
                palette.KeyTextInput("skyplover");
                WaitFor(() => input.Text == "skyplover" && Labels().FirstOrDefault() == titled.Title && vm.HasProjectFilter,
                    "the actual palette found the title in the scoped local project");
                WaitFor(() => Labels().Contains(asked.Title) && Labels().Contains(chatty.Title),
                    "the command palette finds both the original question and two assistant mentions by message text");
                Require(Labels().SequenceEqual([titled.Title, asked.Title, chatty.Title]) && results.SelectedIndex == 0,
                    "titles stay first and unique; the user question beats two assistant hits without leaking other scopes");

                input.Text = "skyplov";
                Pump(40);
                input.Text = ">skyplover";
                Pump(260);
                Require(results.ItemCount == 0, "action mode ignores old or fresh transcript hits");
                input.Text = ">new thread in";
                WaitFor(() => Array.FindIndex(Labels(), IsProjectPicker) >= 0, "the real project submenu is available");
                results.SelectedIndex = Array.FindIndex(Labels(), IsProjectPicker);
                Press(Key.Enter);
                input.Text = "skyplover";
                Pump(240);
                Require(results.ItemCount == 0, "the project picker never shows body results");
                Press(Key.Escape);
                Require(input.Text == ">new thread in" && palette.IsVisible, "Escape returns to the original command query");
                input.Text = "skyplover";
                WaitFor(() => results.ItemCount == 3, "the same transcript results return to the root view");
                Press(Key.Down);
                Require(results.SelectedIndex == 1 && input.IsKeyboardFocusWithin, "Down highlights the user's question");
                var owner = vm.Projects.Single(item => item.Id == "alpha");
                var original = owner.Configuration;
                owner.Configuration = original with { Archived = true };
                Press(Key.Enter);
                Require(palette.IsVisible && vm.ActiveThread?.ThreadId == home.ThreadId && !vm.IsThreadFindOpen,
                    "a result that left the local scope cannot be opened");
                owner.Configuration = original;
                Press(Key.Enter);
                WaitFor(() => !palette.IsVisible && vm.ActiveThread?.ThreadId == asked.ThreadId &&
                    vm.ActiveThreadFindHit is { IsUser: true } hit && hit.TurnId == question.TurnId,
                    "Enter navigates to the exact matching user turn in the conversation");
                Require(vm.ThreadFindQuery == "skyplover" && vm.SearchQuery == "" &&
                    store.ReadSetting("palette.thread-picks.v1") == picks && History().SequenceEqual(saved),
                    "message searches neither save a ranking query nor send a new turn or change sidebar search");

                (string Id, string Title, string Turn, string User, string Assistant)[] History() =>
                    store.ListThreads().SelectMany(thread => thread.Turns.Select(turn =>
                        (thread.ThreadId, thread.Title, turn.TurnId, turn.UserMessage, turn.AssistantMarkdown))).ToArray();
                string[] Labels() => results.Items.Cast<object>().Select(item =>
                    (string)item.GetType().GetProperty("Label")!.GetValue(item)!).ToArray();
                static bool IsProjectPicker(string label) => label is "在项目中新建会话…" or "New conversation in…";
                void Press(Key key)
                {
                    palette.KeyPress(key, RawInputModifiers.None, default, null);
                    if (palette.IsVisible) palette.KeyRelease(key, RawInputModifiers.None, default, null);
                    Pump(90);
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
