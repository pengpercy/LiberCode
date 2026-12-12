using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteNewThread()
    {
        // CommandPalette.browser.test.tsx:149, including the actual filtered digit selection.
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var root = Directory.CreateTempSubdirectory("palette-draft-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "palette.db"));
            foreach (var name in new[] { "server", "lima" })
            {
                store.WriteSetting("project.location:" + name, root.CreateSubdirectory(name).FullName);
                store.WriteSetting(ProjectConfiguration.SettingKey(name), new ProjectConfiguration { Pinned = name == "server" }.Serialize());
                store.CreateThread(name, name, "Existing " + name, Selection);
                store.WriteNewThreadDraft(name, "Unsent " + name, null);
            }

            var vm = new MainWindowViewModel(store);
            vm.ActiveThread = vm.Threads.Single(t => t.ProjectId == "server");
            var main = new MainWindow { Width = 1100, Height = 750, DataContext = vm };
            main.Show();
            try
            {
                Pump(160);
                vm.OpenCommandPaletteCommand.Execute(null);
                Pump(160);
                var palette = (Window)typeof(MainWindow).GetField("_commandPalette", hidden)!.GetValue(main)!;
                var input = palette.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PaletteSearchBox");
                var results = palette.GetVisualDescendants().OfType<ListBox>().Single(t => t.Name == "PaletteResults");
                input.Focus();
                input.Text = ">new thread in";
                Pump(100);
                var command = Array.FindIndex(Labels(), text => text is "在项目中新建会话…" or "New conversation in…");
                Require(command >= 0, "the native palette offers a New conversation in project picker");
                results.SelectedIndex = command;
                Press(Key.Enter);
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                Require(input.Text == "" && input.IsKeyboardFocusWithin && Labels().Contains("server") && Labels().Contains("lima"),
                    "the project submenu starts unfiltered and focused");
                Require(Hint("lima", vm.ShortcutModifier + "2"), "the pinned server project comes before lima");
                input.Text = "li";
                Pump(100);
                Require(Labels().SequenceEqual(["lima"]) && Hint("lima", vm.ShortcutModifier + "1"),
                    "the sole filtered project visibly receives the first shortcut");
                Press(Key.Escape);
                Require(palette.IsVisible && input.Text == ">new thread in" && !vm.IsOverlayOpen,
                    "Escape restores the parent query without opening a draft");
                results.SelectedIndex = Array.FindIndex(Labels(), text => text is "在项目中新建会话…" or "New conversation in…");
                Press(Key.Enter);
                input.Text = "li";
                Pump(100);
                var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
                presenter.PreeditText = "未确定";
                Press(Key.D1, primary);
                presenter.PreeditText = "";
                Press(Key.D2, primary);
                Require(palette.IsVisible && !vm.IsOverlayOpen, "composition and an out-of-range digit cannot open a project");
                var target = vm.Projects.Single(p => p.Id == "lima");
                var original = target.Configuration;
                target.Configuration = original with { Archived = true };
                Press(Key.D1, primary);
                Require(palette.IsVisible && !vm.IsOverlayOpen, "an archived target is not redirected to a different project");
                target.Configuration = original;
                input.Text = "lim";
                Pump(90);
                input.Text = "li";
                Pump(90);
                Press(Key.D1, primary);
                for (var i = 0; i < 90 && !vm.IsNewThreadOpen; i++) Pump(20);
                Pump(130);
                Require(!palette.IsVisible && vm.IsNewThreadOpen && ReferenceEquals(vm.NewThreadProject, target) &&
                    vm.NewThreadPrompt == "Unsent lima" && main.GetVisualDescendants().OfType<WorkspaceFlyout>()
                        .SelectMany(view => view.GetVisualDescendants().OfType<TextBox>())
                        .Any(box => box.IsEffectivelyVisible && box.Text == "Unsent lima"),
                    "the filtered digit opens the exact local project and displays its existing new-conversation draft");
                Require(vm.ActiveThread?.ProjectId == "server" && store.ListThreads().Count == 2 &&
                    store.ListThreads().All(t => t.Turns.Count == 0) && store.ReadNewThreadDraft("server")?.Body == "Unsent server",
                    "the prior conversation and its project draft stay intact, with no send or thread creation");
                Console.WriteLine("Native palette: project filtering, numbered shortcuts, parent query, IME, stale target and project draft.");

                string[] Labels() => results.Items.Cast<object>().Select(item =>
                    (string)item.GetType().GetProperty("Label")!.GetValue(item)!).ToArray();

                bool Hint(string name, string key) => results.GetVisualDescendants().OfType<ListBoxItem>()
                    .Any(row => row.DataContext is { } item && item.GetType().GetProperty("Label")!.GetValue(item) as string == name &&
                        row.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                            text.IsEffectivelyVisible && text.Text?.EndsWith(key, StringComparison.Ordinal) == true));

                void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
                {
                    palette.KeyPress(key, modifiers, default, null);
                    if (palette.IsVisible) palette.KeyRelease(key, modifiers, default, null);
                    Pump(100);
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
