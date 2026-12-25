using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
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
    internal static void NativePaletteEmptyBackspace()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string command = ">switch thread by project  ";
        const string projectQuery = "  NiGhT  ";
        var root = Directory.CreateTempSubdirectory("lc-palette-empty-backspace-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "desktop.db"));
            foreach (var name in new[] { "day", "night" })
                store.WriteSetting("project.location:" + name, root.CreateSubdirectory(name).FullName);
            var home = store.CreateThread("day", "Day", "Release notes", Selection);
            var target = store.CreateThread("night", "Night", "Release notes", Selection);
            var peer = store.CreateThread("night", "Night", "Checkout", Selection);
            store.WriteThreadUiStates([new(home.ThreadId, new(false, false, false, null, true, 0, null, null))]);
            store.WriteComposerDraft(home.ThreadId, "Unsent day");
            store.WriteComposerDraft(target.ThreadId, "Unsent night");
            var history = store.ReadSetting("palette.thread-picks.v1");
            var workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var main = new MainWindow { DataContext = workspace, Width = 1100, Height = 760 };
            main.Show();
            main.Activate();
            try
            {
                WaitFor(() => main.IsActive && workspace.ActiveThread?.ThreadId == home.ThreadId &&
                    workspace.ComposerText == "Unsent day", "actual main restores original local conversation and draft");
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                main.KeyPress(Key.P, primary | RawInputModifiers.Shift, PhysicalKey.P, "p");
                main.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
                Window? Palette() => main.OwnedWindows.SingleOrDefault(w => w.IsVisible &&
                    w.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "PaletteSearchBox"));
                WaitFor(() => Palette() is not null, "actual physical shortcut opens the native command palette");
                var palette = Palette()!;
                var input = palette.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PaletteSearchBox");
                var results = palette.GetVisualDescendants().OfType<ListBox>().Single(t => t.Name == "PaletteResults");
                WaitFor(() => input.IsFocused && string.IsNullOrEmpty(input.Text), "actual root search is focused and empty");
                Press(Key.Back);
                Require(palette.IsVisible && input.IsFocused && string.IsNullOrEmpty(input.Text) && !HasBack() && Unchanged(),
                    "root empty Backspace leaves the actual palette open; no destination changes");
                Enter(command);
                Require(Labels() is ["按项目切换会话…" or "Switch conversation by project…"], "actual unique command is found");
                Press(Key.Enter);
                Require(input.IsFocused && input.Text == "" && Labels().Order().SequenceEqual(["Day", "Night"]) && HasBack(),
                    "actual first picker owned");
                Enter(projectQuery);
                Require(Labels() is ["Night"] && VisibleRow("Night") is not null,
                    "actual project row corresponds to exact preserved mixed-case whitespace query");
                Press(Key.Enter);
                Require(input.IsFocused && input.Text == "" && Labels().Order().SequenceEqual(["Checkout", "Release notes"]) &&
                    ThreadIds().Order().SequenceEqual(new[] { target.ThreadId, peer.ThreadId }.Order()) && HasBack(),
                    "actual second picker owns only the two Night conversations, including same title peer excluded");
                Enter("r");
                Require(input.Text == "r", "actual one-character query is entered");
                // A held delete may clear editable text, but cannot navigate merely
                // because a subsequent keydown of that same held key finds empty.
                DownBack();
                Require(input.IsFocused && input.Text == "" && HasBack(), "nonempty Backspace performs ordinary text deletion");
                DownBack();
                Require(input.IsFocused && input.Text == "" && ThreadIds().Order().SequenceEqual(new[] { target.ThreadId, peer.ThreadId }.Order()),
                    "repeat down without a key-up must not navigate after removing the final character");
                UpBack();
                Press(Key.Back, RawInputModifiers.Shift);
                Require(input.IsFocused && input.Text == "" && ThreadIds().Order().SequenceEqual(new[] { target.ThreadId, peer.ThreadId }.Order()),
                    "modified Backspace cannot pop an empty picker");
                var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
                presenter.PreeditText = "未确定";
                Press(Key.Back);
                presenter.PreeditText = "";
                Pump(100);
                Require(input.IsFocused && input.Text == "" && ThreadIds().Order().SequenceEqual(new[] { target.ThreadId, peer.ThreadId }.Order()) &&
                    VisibleRow("Release notes") is not null && VisibleRow("Checkout") is not null && Unchanged(),
                    "synthetic preedit does not navigate the empty picker, exact real rows and all drafts/history remain unchanged");
                Console.WriteLine("native palette empty Backspace preflight: physical nested local picker with exact empty focused query; ordinary delete, held delete, modifier and synthetic preedit retain both owned Night rows; originals unchanged");

                DownBack();
                if (!(input.IsFocused && input.Text == projectQuery && Labels() is ["Night"] && VisibleRow("Night") is not null))
                    throw new InvalidOperationException("native palette empty Backspace red: fresh unmodified empty submenu Backspace fails to restore exactly one parent query");
                Require(input.CaretIndex == projectQuery.Length && HasBack() && Unchanged(),
                    "restored exact raw parent query and caret, no destination mutation");
                DownBack();
                Require(input.Text == projectQuery && input.CaretIndex == projectQuery.Length && Labels() is ["Night"] && Unchanged(),
                    "another physical keydown without release neither pops another level nor edits the restored parent query");
                UpBack();
                input.SelectAll();
                Press(Key.Back);
                Require(input.IsFocused && input.Text == "" && Labels().Order().SequenceEqual(["Day", "Night"]) && HasBack(),
                    "fresh nonempty deletion clears selected parent query, not the parent mode");
                Press(Key.Back);
                Require(input.IsFocused && input.Text == command && input.CaretIndex == command.Length &&
                    Labels() is ["按项目切换会话…" or "Switch conversation by project…"] && !HasBack() && Unchanged(),
                    "fresh empty parent Backspace returns exactly to original root command query");
                Press(Key.Enter);
                Require(input.Text == "" && HasBack(), "ordinary root action reopens first picker");
                Press(Key.Escape);
                Require(input.Text == command && !HasBack() && palette.IsVisible && Unchanged(),
                    "existing Escape still restores root query unchanged");
                Press(Key.Escape);
                WaitFor(() => !palette.IsVisible, "existing Escape at root closes only the palette");
                Require(Unchanged(), "all underlying local drafts, history, queue and thread destination remain untouched");
                Console.WriteLine("native palette empty Backspace accepted: fresh empty pop one level, raw parent query/caret restored, held/modifier/preedit guarded, root deletion and Escape unchanged");

                bool Unchanged() => workspace.ActiveThread?.ThreadId == home.ThreadId &&
                    workspace.ComposerText == "Unsent day" &&
                    store.ReadComposerDraft(home.ThreadId) == "Unsent day" &&
                    store.ReadComposerDraft(target.ThreadId) == "Unsent night" &&
                    store.ReadComposerQueue().Count == 0 &&
                    store.ReadSetting("palette.thread-picks.v1") == history &&
                    store.ListThreads().Count == 3 && store.ListThreads().All(thread => thread.Turns.Count == 0);
                bool HasBack() => palette.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible &&
                    b.Content is "返回" or "Back");
                string[] Labels() => results.Items.Cast<object>().Select(Label).ToArray();
                string[] ThreadIds() => results.Items.Cast<object>().Select(item => item.GetType()
                    .GetProperty("ThreadId", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    ?.GetValue(item) as string).OfType<string>().ToArray();
                static string Label(object item) => (string)item.GetType().GetProperty("Label")!.GetValue(item)!;
                ListBoxItem? VisibleRow(string label)
                {
                    var item = results.Items.Cast<object>().SingleOrDefault(item => Label(item) == label);
                    return item is null ? null : results.GetVisualDescendants().OfType<ListBoxItem>()
                        .SingleOrDefault(row => row.IsEffectivelyVisible && row.Bounds.Width > 0 && ReferenceEquals(row.DataContext, item));
                }
                void Enter(string text)
                {
                    Require(input.IsFocused, "actual picker input owns focus");
                    input.SelectAll();
                    palette.KeyTextInput(text);
                    Pump(110);
                    Require(input.Text == text, "physical query reached actual picker");
                }
                void DownBack(RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    palette.KeyPress(Key.Back, modifiers, PhysicalKey.Backspace, null);
                    Pump(100);
                }
                void UpBack()
                {
                    palette.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                    Pump(50);
                }
                void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    var physical = key == Key.Back ? PhysicalKey.Backspace : default;
                    palette.KeyPress(key, modifiers, physical, null);
                    if (palette.IsVisible) palette.KeyRelease(key, modifiers, physical, null);
                    Pump(100);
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
