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
    internal static void NativePaletteProjectThreads()
    {
        // CommandPalette.logic.test.ts:355, using two real local pickers, not the remote directory seed.
        const string command = ">switch thread by project  ";
        const string projectQuery = "  NiGhT  ";
        var root = Directory.CreateTempSubdirectory("lc-palette-project-thread-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "desktop.db"));
            foreach (var name in new[] { "day", "night", "hidden" })
                store.WriteSetting("project.location:" + name, root.CreateSubdirectory(name).FullName);
            var home = store.CreateThread("day", "Day", "Release notes", Selection);
            var target = store.CreateThread("night", "Night", "Release notes", Selection);
            store.CreateThread("night", "Night", "Checkout", Selection);
            var archived = store.CreateThread("night", "Night", "Release archived", Selection);
            var tagged = store.CreateThread("night", "Night", "Release private", Selection);
            var hidden = store.CreateThread("hidden", "Hidden", "Release hidden", Selection);
            store.SetThreadTag(tagged.ThreadId, "hold", true);
            store.SetThreadTag(hidden.ThreadId, "hold", true);
            store.WriteSetting("workspace.sidebar.hidden-thread-tags", "hold");
            store.WriteThreadUiStates([
                new(home.ThreadId, new(false, false, false, null, true, 0, null, null)),
                new(archived.ThreadId, new(false, false, true, null, true, null, null, null))]);
            store.WriteComposerDraft(home.ThreadId, "Unsent day");
            store.WriteComposerDraft(target.ThreadId, "Unsent night");
            var history = store.ReadSetting("palette.thread-picks.v1");
            var workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace.Settings, null);
            var main = new MainWindow { DataContext = workspace, Width = 1100, Height = 760 };
            main.Show();
            try
            {
                Pump(180);
                Require(workspace.ActiveThread?.ThreadId == home.ThreadId && workspace.ComposerText == "Unsent day",
                    "startup restored the first sorted local thread and its draft");
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var (palette, input, results) = Open();
                Type(command);
                Require(Labels() is ["按项目切换会话…" or "Switch conversation by project…"],
                    "the native palette needs a project-scoped conversation switcher");
                Press(Key.Enter);
                Require(input.Text == "" && input.IsFocused && Labels().Order().SequenceEqual(["Day", "Night"]),
                    "the focused first picker excludes a project whose only conversation is hidden");
                Type(projectQuery);
                Require(Labels() is ["Night"], "the first picker filters projects without normalizing away the original text");
                Press(Key.D1, primary);
                Require(input.Text == "" && input.IsFocused && Labels().Order().SequenceEqual(["Checkout", "Release notes"]),
                    "the numbered project enters its own local conversation picker, excluding hidden and archived rows");
                Type("release");
                Require(Labels() is ["Release notes"], "same title in another project cannot enter this picker");
                var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
                foreach (var key in new[] { Key.Escape, Key.Enter })
                {
                    presenter.PreeditText = "未确定";
                    Press(key);
                    Require(palette.IsVisible && input.Text == "release" && Labels() is ["Release notes"],
                        "IME preedit consumes neither a navigation level nor a result");
                }
                presenter.PreeditText = "";
                Press(Key.D1, primary);
                Require(palette.IsVisible && workspace.ActiveThread?.ThreadId == home.ThreadId,
                    "numbered project shortcuts cannot select a conversation");
                input.SelectAll();
                Press(Key.Back);
                Require(input.Text == "" && results.ItemCount == 2, "the innermost search can be cleared");
                Press(Key.Escape);
                Require(input.IsFocused && input.Text == projectQuery && input.CaretIndex == projectQuery.Length &&
                    Labels() is ["Night"], "Escape restores the exact untrimmed project query and its filtered results");
                Click(palette, Back());
                Require(input.IsFocused && input.Text == command && input.CaretIndex == command.Length &&
                    results.ItemCount == 1 && workspace.ActiveThread?.ThreadId == home.ThreadId && !workspace.IsOverlayOpen,
                    "the visible Back button restores the actions-only query, not a grandchild's text");
                Press(Key.Enter);
                Type(projectQuery);
                Press(Key.Enter);
                Type("checkout");
                Click(palette, Back());
                Require(input.Text == projectQuery && Labels() is ["Night"], "Back also returns exactly one level from a nonempty thread query");
                Press(Key.Escape);
                Require(input.Text == command && palette.IsVisible, "Escape from the project picker restores the root");
                Press(Key.Escape);
                Require(!palette.IsVisible && workspace.ComposerText == "Unsent day", "only Escape at root dismisses the palette");

                (palette, input, results) = Open();
                Require(string.IsNullOrEmpty(input.Text) && !palette.GetVisualDescendants().OfType<Button>().Any(IsBack),
                    "closing and reopening has no residual picker stack or query");
                Type(command);
                Press(Key.Enter);
                Type(projectQuery);
                Press(Key.Enter);
                Type("release");
                var owner = workspace.Projects.Single(p => p.Id == "night");
                var saved = owner.Configuration;
                // Simulate a project becoming unavailable while its old result is still displayed.
                owner.Configuration = saved with { Archived = true };
                Press(Key.Enter);
                Require(palette.IsVisible && workspace.ActiveThread?.ThreadId == home.ThreadId && workspace.ComposerText == "Unsent day",
                    "a stale row never falls through to the same title in a different project");
                owner.Configuration = saved;
                Type("release notes");
                Press(Key.Enter);
                WaitFor(() => !palette.IsVisible && workspace.ActiveThread?.ThreadId == target.ThreadId &&
                    workspace.ComposerText == "Unsent night", "the live picker opens the exact local target with its own draft");
                Require(store.ReadComposerDraft(home.ThreadId) == "Unsent day" &&
                    store.ReadSetting("palette.thread-picks.v1") == history && store.ReadComposerQueue().Count == 0 &&
                    store.ListThreads().Count == 6 && store.ListThreads().All(t => t.Turns.Count == 0),
                    "switching sends nothing, creates nothing and does not promote a scoped query into global search history");
                Console.WriteLine("Native project conversation picker: two search levels, Back/Escape, local scope and draft ownership.");

                (Window, TextBox, ListBox) Open()
                {
                    main.Activate();
                    main.KeyPress(Key.P, primary | RawInputModifiers.Shift, PhysicalKey.P, "p");
                    main.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
                    Pump(180);
                    var window = main.OwnedWindows.Single(w => w.IsVisible &&
                        w.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "PaletteSearchBox"));
                    return (window, window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PaletteSearchBox"),
                        window.GetVisualDescendants().OfType<ListBox>().Single(t => t.Name == "PaletteResults"));
                }

                static bool IsBack(Button button) => button.IsEffectivelyVisible && button.Content is "返回" or "Back";
                Button Back() => palette.GetVisualDescendants().OfType<Button>().Single(IsBack);
                string[] Labels() => results.Items.Cast<object>().Select(item =>
                    (string)item.GetType().GetProperty("Label")!.GetValue(item)!).ToArray();
                void Type(string text)
                {
                    Require(input.IsFocused, "the active picker owns search focus");
                    input.SelectAll();
                    palette.KeyTextInput(text);
                    Pump(110);
                    Require(input.Text == text, "native input reached the current picker");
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
                Close(workspace);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
