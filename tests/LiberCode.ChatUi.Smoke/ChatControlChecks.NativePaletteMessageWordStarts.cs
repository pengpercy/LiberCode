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
    internal static void NativePaletteMessageWordStarts()
    {
        // Frozen paletteSearch.test.ts:615, 1806c1821b33887e. The three mounted
        // fixtures isolate a short ASCII query and the decomposed camel start.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("lc-palette-message-word-starts-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "palette.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            const string project = "palette-message-word-starts";
            store.WriteSetting("project.location:" + project, root.CreateSubdirectory("workspace").FullName);
            var home = store.CreateThread(project, "Local", "Landing conversation", Selection);
            var camel = store.CreateThread(project, "Local", "Indexed build notes", Selection);
            var lower = store.CreateThread(project, "Local", "Negative control", Selection);
            var accented = store.CreateThread(project, "Local", "Unicode control", Selection);
            var prefix = store.CreateThread(project, "Local", "Prefix control", Selection);
            var camelText = "Saved the drafts. We trustfts first. " + string.Concat(Enumerable.Repeat("More notes. ", 40)) + "Then enableFTS.";
            const string lowerText = "We trustfts for the build.";
            const string accentedText = "Open Cafe\u0301Tools";
            var earlierInteriorOffset = camelText.IndexOf("fts", StringComparison.OrdinalIgnoreCase);
            var laterCamelOffset = camelText.IndexOf("FTS", StringComparison.Ordinal);
            Require(earlierInteriorOffset >= 0 && laterCamelOffset > earlierInteriorOffset,
                "same saved turn has an earlier lowercase interior and a later eligible camel boundary");
            var camelTurn = store.AppendTurn(camel.ThreadId, camelText, "", Selection);
            store.AppendTurn(camel.ThreadId, "Later unrelated record", "", Selection);
            store.AppendTurn(lower.ThreadId, lowerText, "", Selection);
            var accentTurn = store.AppendTurn(accented.ThreadId, accentedText, "", Selection);
            store.AppendTurn(accented.ThreadId, "Later unrelated record", "", Selection);
            const string prefixText = "We trustdbs, then enableDBSmore.";
            var prefixTurn = store.AppendTurn(prefix.ThreadId, prefixText, "", Selection);
            var before = History();
            var picks = store.ReadSetting("palette.thread-picks.v1");
            var vm = new MainWindowViewModel(store) { ActiveThread = home };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ToggleProjectFilter(home);
            var main = new MainWindow { Width = 1100, Height = 740, DataContext = vm };
            main.Show();
            try
            {
                Pump(140);
                var first = Open();
                Search(first, "drafts");
                Require(Labels(first.Results).SequenceEqual([camel.Title]) && vm.ActiveThread?.ThreadId == home.ThreadId,
                    "actual scoped palette message search reads the ordinary durable user words, not title metadata");
                Console.WriteLine("W1125 native preflight: mounted scoped palette found the ordinary saved message by body text.");

                Search(first, "fts");
                var labels = Labels(first.Results);
                if (labels.Length == 0)
                    Console.WriteLine("W1125 native old outcome: the mounted palette omitted the saved enableFTS message.");
                Require(labels.SequenceEqual([camel.Title]),
                    "W1125 red: short fts must find the saved enableFTS camel boundary without matching lowercase trustfts.");
                Require(Details(first.Results).Single().Contains("enableFTS", StringComparison.Ordinal) &&
                    first.Results.SelectedIndex == 0 && first.Input.IsKeyboardFocusWithin,
                    "the selected real palette row shows the authoritative saved spelling");
                OpenSelected(first.Palette);
                WaitFor(() => !first.Palette.IsVisible && vm.ActiveThread?.ThreadId == camel.ThreadId &&
                    vm.ActiveThreadFindHit is { IsUser: true } hit && hit.TurnId == camelTurn.TurnId &&
                    hit.Offset == laterCamelOffset && vm.IsThreadFindOpen && VisibleFind("FTS"),
                    "Enter opens the actual saved user turn at the later raw UTF-16 camel offset, not the earlier lowercase occurrence or latest turn");
                Require(vm.ThreadFindQuery == "FTS", "the displayed literal find preserves authoritative source spelling");

                var second = Open();
                Search(second, "tools");
                Require(Labels(second.Results).SequenceEqual([accented.Title]) &&
                    Details(second.Results).Single().Contains(accentedText, StringComparison.Ordinal) &&
                    second.Results.SelectedIndex == 0 && second.Input.IsKeyboardFocusWithin,
                    "a decomposed accent remains in the mounted message preview and does not hide its camel start");
                OpenSelected(second.Palette);
                WaitFor(() => !second.Palette.IsVisible && vm.ActiveThread?.ThreadId == accented.ThreadId &&
                    vm.ActiveThreadFindHit is { IsUser: true, Offset: 10 } hit && hit.TurnId == accentTurn.TurnId &&
                    vm.IsThreadFindOpen && VisibleFind("Tools"),
                    "actual transcript Find opens decomposed CaféTools at the frozen UTF-16 Tools start");
                Require(vm.ThreadFindQuery == "Tools" && accentedText.AsSpan(10, 5).SequenceEqual("Tools") &&
                    vm.SearchQuery == "" && store.ReadSetting("palette.thread-picks.v1") == picks && History().SequenceEqual(before),
                    "the exact UTF-16 range is [10,15), and neither palette body search edits history, ranking or sidebar search");
                var third = Open();
                Search(third, "dbs");
                Require(Labels(third.Results).SequenceEqual([prefix.Title]) &&
                    Details(third.Results).Single().Contains(prefixText, StringComparison.Ordinal),
                    "a camel-case prefix is ranked higher than the earlier lowercase interior in the same saved turn");
                OpenSelected(third.Palette);
                WaitFor(() => !third.Palette.IsVisible && vm.ActiveThread?.ThreadId == prefix.ThreadId &&
                    vm.ActiveThreadFindHit is { IsUser: true } hit && hit.TurnId == prefixTurn.TurnId &&
                    hit.Offset == prefixText.IndexOf("DBS", StringComparison.Ordinal) &&
                    vm.IsThreadFindOpen && VisibleFind(vm.ThreadFindQuery) &&
                    string.Equals(vm.ThreadFindQuery, "dbs", StringComparison.OrdinalIgnoreCase),
                    "a typed lowercase Find query still selects the later ranked camel prefix using the exact saved offset");
                Console.WriteLine("W1125 native palette word starts: short camel accepted, lowercase interior rejected, saved UTF-16 turns opened.");
            }
            finally
            {
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            bool VisibleFind(string sourceSpelling) => main.GetVisualDescendants().OfType<TextBox>().Any(box =>
                box.Name == "ThreadFindField" && box.IsEffectivelyVisible && box.Text == sourceSpelling);

            (Window Palette, TextBox Input, ListBox Results) Open()
            {
                vm.OpenCommandPaletteCommand.Execute(null);
                var field = typeof(MainWindow).GetField("_commandPalette", hidden)!;
                WaitFor(() => field.GetValue(main) is Window { IsVisible: true }, "the actual local command palette opens");
                var active = (Window)field.GetValue(main)!;
                var input = active.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PaletteSearchBox");
                var rows = active.GetVisualDescendants().OfType<ListBox>().Single(t => t.Name == "PaletteResults");
                Pump(120);
                return (active, input, rows);
            }

            static void Search((Window Palette, TextBox Input, ListBox Results) palette, string text)
            {
                Require(palette.Input.IsFocused || palette.Input.Focus(), "the actual palette input owns focus");
                palette.Input.SelectAll();
                palette.Palette.KeyTextInput(text);
                var work = palette.Palette.GetType().GetField("_messageSearch", hidden)!;
                WaitFor(() => palette.Input.Text == text && work.GetValue(palette.Palette) is null,
                    "the actual scoped body query has settled: " + text);
            }

            static void OpenSelected(Window palette)
            {
                palette.KeyPress(Key.Enter, RawInputModifiers.None, default, null);
                if (palette.IsVisible) palette.KeyRelease(Key.Enter, RawInputModifiers.None, default, null);
                Pump(90);
            }

            static string[] Labels(ListBox list) => list.Items.Cast<object>()
                .Select(item => (string)item.GetType().GetProperty("Label")!.GetValue(item)!).ToArray();
            static string[] Details(ListBox list) => list.Items.Cast<object>()
                .Select(item => (string)item.GetType().GetProperty("Detail")!.GetValue(item)!).ToArray();
            (string Id, string Turn, string User, string Assistant)[] History() => store.ListThreads()
                .SelectMany(thread => thread.Turns.Select(turn =>
                    (thread.ThreadId, turn.TurnId, turn.UserMessage, turn.AssistantMarkdown))).ToArray();
        }
        finally { root.Delete(recursive: true); }
    }
}
