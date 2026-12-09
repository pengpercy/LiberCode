using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using System.Diagnostics;
using System.Reflection;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void SettingsAndPaletteAcceptance()
    {
        using var temp = new FixtureSettingsDirectory();
        using var db = new SqliteOrchestrationEngine(Path.Combine(temp.Path, "settings.db"));
        db.WriteSetting("project.location:fixture-palette", temp.Path);
        var thread = db.CreateThread("fixture-palette", "Fixture project", "Fixture conversation", Selection);
        var prefix = db.CreateThread("fixture-palette", "Fixture project", "Authentication cleanup", Selection);
        var middle = db.CreateThread("fixture-palette", "Fixture project", "Fix oauth redirect", Selection);
        var whole = db.CreateThread("fixture-palette", "Fixture project", "Share auth across worktrees", Selection);
        db.CreateThread("fixture-palette", "Fixture project", "Re\u0301sume\u0301 全文搜索", Selection);
        var workspace = new MainWindowViewModel(db) { ActiveThread = db.GetThread(thread.ThreadId) };
        var privateHome = new ProjectOption("fixture-min-path", "Fixture path", "local", "/Users/privatealice/code/treeline");
        workspace.Projects.Add(privateHome);
        var prior = workspace.ActiveThread;
        Require(prior is not null, "existing conversation checks device setting precedence");
        db.WriteSetting("fixture.unconsumed.preference", "kept");
        var window = new MainWindow { DataContext = workspace, Width = 1160, Height = 740 };
        var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        window.Show();
        try
        {
            Pump(150);
            var button = window.FindControl<Button>("CommandPaletteButton")!;
            Require(AutomationProperties.GetName(button) is "命令面板" or "Command Palette", "the real toolbar entry has a name");
            Require(button.Focus(), "toolbar command is reachable with keyboard focus");
            var paletteChord = mod | RawInputModifiers.Shift;
            Press(window, Key.P, paletteChord | RawInputModifiers.Alt, PhysicalKey.P, "p");
            Press(window, Key.Right, paletteChord, PhysicalKey.P, null);
            Require(!window.OwnedWindows.Any(child => child.IsVisible && child.GetVisualDescendants().OfType<TextBox>()
                    .Any(item => item.Name == "PaletteSearchBox")),
                "an extra modifier and a named navigation key on the physical P key do not open the palette");
            Press(window, Key.OemComma, paletteChord, PhysicalKey.P, ",");
            var palette = Owned("PaletteSearchBox");
            var query = palette.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "PaletteSearchBox");
            var results = palette.GetVisualDescendants().OfType<ListBox>().Single(x => x.Name == "PaletteResults");
            Require(query.IsKeyboardFocusWithin && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(query)) &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetName(results)), "palette opens from real key route with named results and search focus");
            query.Text = "sidebar";
            Pump(100);
            Require(results.ItemCount == 1 && results.SelectedIndex == 0, "only the sidebar command matches a visible query");
            var row = results.GetVisualDescendants().OfType<ListBoxItem>().Single(item => item.IsEffectivelyVisible);
            Require(AutomationProperties.GetName(row) is "侧边栏" or "Sidebar", "native selectable entry has an explicit screen reader name");
            Press(palette, Key.Escape);
            Wait(() => !palette.IsVisible && button.IsKeyboardFocusWithin, "Escape closes palette without action and returns focus");

            Click(window, button);
            palette = Owned("PaletteSearchBox");
            query = palette.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "PaletteSearchBox");
            results = palette.GetVisualDescendants().OfType<ListBox>().Single(x => x.Name == "PaletteResults");
            query.Text = "missing no such command";
            Pump(80);
            Press(palette, Key.Enter);
            Require(palette.IsVisible && results.ItemCount == 0, "Enter with no result cannot activate an old selection");
            query.Text = "settings access";
            Pump(80);
            Require(results.ItemCount == 1, "real settings page is searchable by its stable command keywords");
            Press(palette, Key.Enter);
            var settings = Owned("SettingsSearch");
            var search = settings.FindControl<TextBox>("SettingsSearch")!;
            Require(search.IsKeyboardFocusWithin && workspace.Settings.SelectedPage?.Name == "Access", "palette invokes the real settings page with search focus");

            var permission = settings.GetVisualDescendants().OfType<ComboBox>().Single(combo => combo.IsEffectivelyVisible &&
                combo.DataContext is SettingRowViewModel { Name: "默认权限模式" });
            var setting = (SettingRowViewModel)permission.DataContext!;
            Require(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(permission)) &&
                !string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(permission)), "permission control announces its scope");
            permission.SelectedItem = setting.DisplayOptions[0]; // Approval required.
            Pump(120);
            var saved = db.ReadSetting("client.threads.defaultPermission");
            Require(setting.Value == "需审批", $"permission combo updates its setting row (value: {setting.Value}, selected: {permission.SelectedItem})");
            Require(workspace.DefaultRuntimeMode == RuntimeMode.ApprovalRequired, "the composer consumes the new device default");
            Require(saved == nameof(RuntimeMode.ApprovalRequired), $"the device default is written to SQLite (saved: {saved})");
            Require(workspace.ActiveThread?.RuntimeMode == prior!.RuntimeMode, "the default never overwrites the current conversation");
            var reopened = new MainWindowViewModel(db);
            try { Require(reopened.DefaultRuntimeMode == RuntimeMode.ApprovalRequired, "a reopened workspace consumes the saved default"); }
            finally { CloseWorkspace(reopened); }

            search.Text = "日志级别";
            Pump(100);
            Require(!workspace.Settings.HasMatches && db.ReadSetting("fixture.unconsumed.preference") == "kept",
                "unwired option has no editable/searchable result, unrelated device data is retained");
            settings.Close();
            Pump(120);
            Press(window, Key.K, mod);
            Wait(() => window.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "ThreadSearchField" &&
                box.IsKeyboardFocusWithin), "existing direct conversation search still opens with Mod+K");
            Press(window, Key.Escape);
            Click(window, button);
            palette = Owned("PaletteSearchBox");
            query = palette.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "PaletteSearchBox");
            results = palette.GetVisualDescendants().OfType<ListBox>().Single(x => x.Name == "PaletteResults");
            query.Text = "auth";
            Pump(80);
            Require(results.ItemCount == 3 && Enumerable.Range(0, results.ItemCount).Select(index =>
                    AutomationProperties.GetName(results.ContainerFromIndex(index)!)).SequenceEqual([whole.Title, prefix.Title, middle.Title]),
                "native rows put whole title words before prefixes and substrings");
            query.Text = "resume 搜索";
            Pump(80);
            Require(results.ItemCount == 1 && AutomationProperties.GetName(results.ContainerFromIndex(0)!)?.EndsWith("全文搜索", StringComparison.Ordinal) == true,
                "native thread search combines accent-insensitive and Chinese words");
            query.Text = "privatealice";
            Pump(80);
            Require(results.ItemCount == 0, "native project lookup never indexes the home account name");
            query.Text = "code/treeline";
            Pump(80);
            Require(results.ItemCount == 1 &&
                AutomationProperties.GetHelpText(results.ContainerFromIndex(0)!)?.EndsWith(" · code/treeline", StringComparison.Ordinal) == true, "native project result shows only the minimized project path");
            Press(palette, Key.Enter);
            settings = Owned("SettingsSearch");
            Require(ReferenceEquals(workspace.Settings.SelectedProject, privateHome), "choosing a project opens that exact existing project setting");
            settings.Close();
            Pump(120);
            Click(window, button);
            palette = Owned("PaletteSearchBox");
            query = palette.GetVisualDescendants().OfType<TextBox>().Single(x => x.Name == "PaletteSearchBox");
            query.Text = "share auth";
            Pump(80);
            Press(palette, Key.Enter);
            Wait(() => !palette.IsVisible && workspace.ActiveThread?.ThreadId == whole.ThreadId,
                "choosing a palette result opens that exact existing native thread");
            Require(db.GetThread(whole.ThreadId)?.Title == whole.Title, "no replacement thread is created");
            LocalWorkflowAcceptance(window, db.DatabasePath, mod);
        }
        finally
        {
            foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
            window.Close();
            CloseWorkspace(workspace);
        }

        Window Owned(string control)
        {
            Window? owned = null;
            Wait(() => (owned = window.OwnedWindows.FirstOrDefault(child => child.IsVisible &&
                child.GetVisualDescendants().OfType<Control>().Any(item => item.Name == control))) is not null, "expected real window " + control);
            return owned!;
        }

        static void Press(Window target, Key key, RawInputModifiers modifiers = RawInputModifiers.None,
            PhysicalKey physical = default, string? keySymbol = null)
        {
            target.KeyPress(key, modifiers, physical, keySymbol);
            if (target.IsVisible) target.KeyRelease(key, modifiers, physical, keySymbol);
            Pump(85);
        }

        static void Wait(Func<bool> check, string message)
        {
            var watch = Stopwatch.StartNew();
            while (!check() && watch.Elapsed < TimeSpan.FromSeconds(5)) Pump(25);
            Require(check(), message);
            Pump(100);
        }

        static void CloseWorkspace(MainWindowViewModel model) => typeof(MainWindowViewModel)
            .GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(model, null);

        Console.WriteLine("Settings and palette: toolbar and keyboard, named options, focus return, real device default persistence, hidden inert rows.");
    }

    private sealed class FixtureSettingsDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("libercode-settings-palette-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
