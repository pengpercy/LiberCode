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
    internal static void NativePaletteRootRecent()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string homeTitle = "Home anchor 8382";
        const string historyKey = "palette.thread-picks.v1";
        var root = Directory.CreateTempSubdirectory("lc-palette-root-recent-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "desktop.db"));
            foreach (var project in new[] { "home", "atlas", "birch" })
                store.WriteSetting("project.location:" + project, root.CreateSubdirectory(project).FullName);
            var home = store.CreateThread("home", "Home", homeTitle, Selection);
            var authored = DateTimeOffset.UtcNow.AddDays(-4);
            var entries = Enumerable.Range(0, 15).Select(i =>
                store.CreateThread(i % 2 == 0 ? "atlas" : "birch", i % 2 == 0 ? "Atlas" : "Birch",
                    $"Recent fixture {i:00}", Selection)).ToArray();
            var hiddenThread = store.CreateThread("atlas", "Atlas", "Hidden recent", Selection);
            var archived = store.CreateThread("atlas", "Atlas", "Archived recent", Selection);
            var side = store.CreateLocalSideChat(entries[0].ThreadId, entries[0].ProjectId, "Side recent", Selection,
                entries[0].RuntimeMode, entries[0].InteractionMode)!;
            Require(side.LocalSideChatParentId == entries[0].ThreadId, "real SQLite side thread is separately owned");
            // Authored times deliberately run opposite to insertion/activity
            // time for the oldest entries; automated wake must not outrank a
            // more recently authored user message.
            for (var i = entries.Length - 1; i >= 0; i--)
                store.AppendTurn(entries[i].ThreadId, "Human fixture", "", Selection,
                    execution: new(Selection, null, null, UserMessageAt: authored.AddMinutes(i * 10)));
            store.AppendTurn(entries[1].ThreadId, "Background wake", "", Selection,
                execution: new(Selection, null, null, IsAgentWake: true, UserMessageAt: authored.AddDays(2)));
            foreach (var id in new[] { hiddenThread.ThreadId, archived.ThreadId, side.ThreadId, home.ThreadId })
                store.AppendTurn(id, "Newer human fixture", "", Selection,
                    execution: new(Selection, null, null, UserMessageAt: authored.AddDays(1)));
            store.SetThreadTag(hiddenThread.ThreadId, "hold", true);
            store.WriteSetting("workspace.sidebar.hidden-thread-tags", "hold");
            store.WriteThreadUiStates([
                new(home.ThreadId, new(false, false, false, null, true, 0, null, null)),
                new(archived.ThreadId, new(false, false, true, null, true, null, null, null))]);
            store.WriteComposerDraft(home.ThreadId, "Retain home draft");
            store.WriteComposerDraft(entries[0].ThreadId, "Retain recently opened draft");
            var turns = store.ListThreads().ToDictionary(thread => thread.ThreadId, thread => thread.Turns.Count);
            var workspace = new MainWindowViewModel(store) { ActiveThread = store.GetThread(home.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var main = new MainWindow { Width = 1180, Height = 780, DataContext = workspace };
            main.Show();
            main.Activate();
            try
            {
                WaitFor(() => main.IsActive && workspace.ActiveThread?.ThreadId == home.ThreadId &&
                    workspace.ComposerText == "Retain home draft", "actual original owner and unsent home draft mounted");
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                // Generate the existing trusted receipt via a real palette
                // search and guarded destination activation, not fabricated pick JSON.
                var (palette, query, results) = Open();
                SearchAndActivate(entries[0].Title, entries[0].ThreadId);
                WaitFor(() => workspace.ActiveThread?.ThreadId == entries[0].ThreadId && workspace.ComposerText == "Retain recently opened draft" &&
                    store.ReadPaletteThreadPicks(DateTimeOffset.UtcNow).Any(pick => pick.ThreadId == entries[0].ThreadId &&
                        pick.At > authored.AddMinutes(140)), "actual selected old conversation records a durable newer palette-open receipt");
                (palette, query, results) = Open();
                SearchAndActivate(home.Title, home.ThreadId);
                WaitFor(() => workspace.ActiveThread?.ThreadId == home.ThreadId && workspace.ComposerText == "Retain home draft" &&
                    store.ReadPaletteThreadPicks(DateTimeOffset.UtcNow).Any(pick => pick.ThreadId == home.ThreadId),
                    "actual return to home creates separate receipt; active thread is excluded");
                var history = store.ReadSetting(historyKey);
                Require(!string.IsNullOrEmpty(history) && Unchanged() &&
                    store.GetThread(entries[1].ThreadId)!.Turns[0].Execution?.UserMessageAt == authored.AddMinutes(10) &&
                    store.GetThread(entries[1].ThreadId)!.Turns[1].Execution is { IsAgentWake: true },
                    "real authored/agent distinction, prior real palette opens and original independent drafts established");
                (palette, query, results) = Open();
                var expected = new[] { entries[0].ThreadId }.Concat(entries.Skip(4).Reverse().Select(thread => thread.ThreadId)).ToArray();
                Require(expected.Length == 12 && palette.IsVisible && query.IsFocused && string.IsNullOrEmpty(query.Text) &&
                    results.Items.Cast<object>().Any(item => Kind(item) == 0) &&
                    !results.Items.Cast<object>().Any(item => Kind(item) == 2) && Unchanged() &&
                    store.ReadSetting(historyKey) == history, "actual blank root contains actions, no project rows, exact local original state remains");
                Console.WriteLine("native palette root recent preflight: real empty focused root, 15 authored local peers plus newer active/hidden/archive/side; real prior guarded palette open receipt; actions retained and originals unchanged");

                var displayed = ThreadRows().Select(item => ThreadId(item)!).ToArray();
                if (displayed.Length == 0)
                    throw new InvalidOperationException("native palette root recent red: actual blank root has no recent local thread rows");
                Require(displayed.SequenceEqual(expected) && displayed.Distinct().Count() == 12 &&
                    !displayed.Contains(home.ThreadId) && !displayed.Contains(hiddenThread.ThreadId) &&
                    !displayed.Contains(archived.ThreadId) && !displayed.Contains(side.ThreadId) && !displayed.Contains(entries[1].ThreadId),
                    "blank root exact 12 local rows in last authored or trusted opened order, excluding current and ineligible peers");
                var rowKinds = results.Items.Cast<object>().Select(Kind).ToArray();
                Require(rowKinds.TakeWhile(kind => kind == 0).Count() > 0 &&
                    rowKinds.SkipWhile(kind => kind == 0).All(kind => kind == 1),
                    "ordinary available command actions precede recent local conversations");
                SelectThreadRow(entries[0].ThreadId);
                Require(query.IsFocused && ThreadId(results.SelectedItem!) == entries[0].ThreadId &&
                    VisibleSelected(entries[0].ThreadId) && Unchanged() && store.ReadSetting(historyKey) == history,
                    "actual keyboard traversal scrolls to exact mounted recent thread without opening it");
                Press(Key.Enter);
                WaitFor(() => !palette.IsVisible && workspace.ActiveThread?.ThreadId == entries[0].ThreadId &&
                    workspace.ComposerText == "Retain recently opened draft",
                    "actual Enter on recent row uses the same guarded local conversation destination");
                Require(Unchanged(requireHome: false) && store.ReadSetting(historyKey) == history,
                    "blank recent activation preserves both drafts, all thread history, queue and existing pick history");
                Console.WriteLine("native palette root recent accepted: exact bounded 12 local recents from authored and trusted opened activity, active/hidden/archive/side excluded, actions and guarded destination unchanged");

                bool Unchanged(bool requireHome = true) =>
                    (!requireHome || workspace.ActiveThread?.ThreadId == home.ThreadId && workspace.ComposerText == "Retain home draft") &&
                    store.ReadComposerDraft(home.ThreadId) == "Retain home draft" &&
                    store.ReadComposerDraft(entries[0].ThreadId) == "Retain recently opened draft" &&
                    store.ReadComposerQueue().Count == 0 &&
                    store.ListThreads().Count == turns.Count &&
                    store.ListThreads().All(thread => turns.TryGetValue(thread.ThreadId, out var count) && thread.Turns.Count == count);

                (Window, TextBox, ListBox) Open()
                {
                    main.Activate();
                    main.KeyPress(Key.P, primary | RawInputModifiers.Shift, PhysicalKey.P, "p");
                    main.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
                    Window? Find() => main.OwnedWindows.SingleOrDefault(w => w.IsVisible &&
                        w.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "PaletteSearchBox"));
                    WaitFor(() => Find() is not null, "actual physical shortcut opens palette");
                    var window = Find()!;
                    var input = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PaletteSearchBox");
                    var list = window.GetVisualDescendants().OfType<ListBox>().Single(t => t.Name == "PaletteResults");
                    WaitFor(() => input.IsFocused && string.IsNullOrEmpty(input.Text), "actual root query focused and empty");
                    return (window, input, list);
                }

                static int Kind(object item) => (int)item.GetType().GetProperty("Kind")!.GetValue(item)!;
                static string? ThreadId(object item) => item.GetType().GetProperty("ThreadId",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(item) as string;
                IEnumerable<object> ThreadRows() => results.Items.Cast<object>().Where(item => Kind(item) == 1 && ThreadId(item) is not null);
                void SearchAndActivate(string title, string id)
                {
                    query.SelectAll();
                    palette.KeyTextInput(title);
                    WaitFor(() => query.IsFocused && query.Text == title && ThreadRows().Any(item => ThreadId(item) == id),
                        "actual title search returns exact local fixture");
                    SelectThreadRow(id);
                    Press(Key.Enter);
                    WaitFor(() => !palette.IsVisible && workspace.ActiveThread?.ThreadId == id, "actual guarded activation completes");
                }
                void SelectThreadRow(string id)
                {
                    var count = results.ItemCount;
                    for (var n = 0; n <= count && (results.SelectedItem is not { } item || ThreadId(item) != id); n++)
                        Press(Key.Down);
                    WaitFor(() => results.SelectedItem is { } selected && ThreadId(selected) == id && VisibleSelected(id),
                        "actual physical keyboard traversal mounts exact selected result");
                }
                bool VisibleSelected(string id) => results.SelectedItem is { } selected && ThreadId(selected) == id &&
                    results.GetVisualDescendants().OfType<ListBoxItem>().Any(row => row.IsEffectivelyVisible &&
                        row.Bounds.Width > 0 && row.Bounds.Height > 0 && ReferenceEquals(row.DataContext, selected));
                void Press(Key key)
                {
                    palette.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
                    if (palette.IsVisible) palette.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
                    Pump(40);
                }
            }
            finally
            {
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
