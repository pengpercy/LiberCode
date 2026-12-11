using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    internal static void NativeSidebarNavigationPreferences()
    {
        const string key = "sidebar.hidden-navigation-entries";
        var directory = Directory.CreateTempSubdirectory("libercode-sidebar-navigation-prefs-");
        try
        {
            var file = Path.Combine(directory.FullName, "desktop.db");
            using var database = new SqliteOrchestrationEngine(file);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(file);
            var workspace = new MainWindowViewModel(database);
            var window = new MainWindow { DataContext = workspace, Width = 1140, Height = 800 };
            var settings = new SettingsWindow { DataContext = workspace.Settings, Width = 900, Height = 775 };
            window.Show();
            settings.Show();
            try
            {
                OpenAppearance();
                var originalTheme = observer.ReadSetting("theme");
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var pull = SidebarTool(sidebar, workspace, "Pull requests");
                var issues = SidebarTool(sidebar, workspace, "Issues");
                var usage = SidebarTool(sidebar, workspace, "用量");
                var scheduled = SidebarTool(sidebar, workspace, "定时任务");
                Require(pull.IsEffectivelyVisible && issues.IsEffectivelyVisible && usage.IsEffectivelyVisible && scheduled.IsEffectivelyVisible,
                    "all three native shortcut controls and the fixed scheduled button are initially visible");
                var candidate = FindButton("SidebarNavigationEntriesTrigger");
                Require(candidate is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "the existing native Appearance page exposes a sidebar navigation entries menu");
                var trigger = candidate!;
                Require(CountLabel(3), "the actual native settings trigger initially describes all three visible entries");
                Click(settings, trigger);
                var flyout = (Flyout)trigger.Flyout!;
                Await(() => flyout.IsOpen, "the native settings opens the optional-shortcut popover");
                var issueOption = ((StackPanel)flyout.Content!).Children.OfType<CheckBox>()
                    .Single(x => x.Name == "SidebarNavigationIssuesOption");
                Require(issueOption.IsChecked == true && issueOption.IsEffectivelyVisible, "the actual Issues toggle initially displays checked");
                var host = TopLevel.GetTopLevel(issueOption)!;
                var target = issueOption.TranslatePoint(new Point(issueOption.Bounds.Width / 2, issueOption.Bounds.Height / 2), host)!.Value;
                host.MouseMove(target);
                host.MouseDown(target, MouseButton.Left);
                host.MouseUp(target, MouseButton.Left);
                Await(() => issueOption.IsChecked == false && flyout.IsOpen && CountLabel(2) && !issues.IsEffectivelyVisible,
                    "clicking Issues immediately removes only that native shortcut and keeps the multi-select popup open");
                Require(pull.IsEffectivelyVisible && usage.IsEffectivelyVisible && scheduled.IsEffectivelyVisible &&
                    observer.ReadSetting(key) == "2" && observer.ReadSetting("theme") == originalTheme,
                    "the persisted shortcut preference is independent of the theme and fixed sidebar actions");

                // Model the Escape press in the still-open checkbox popover.
                issueOption.Focus();
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Await(() => !flyout.IsOpen && settings.IsVisible && FindButton("ResetSidebarNavigationButton") is not null,
                    "Escape closes only this popover and the reset action remains visible");
                var reopened = new MainWindowViewModel(observer);
                var reopenedWindow = new MainWindow { DataContext = reopened, Width = 1140, Height = 800 };
                try
                {
                    reopenedWindow.Show();
                    var restoredSidebar = reopenedWindow.FindControl<WorkspaceSidebar>("Sidebar")!;
                    Await(() => !SidebarTool(restoredSidebar, reopened, "Issues").IsEffectivelyVisible &&
                        SidebarTool(restoredSidebar, reopened, "Pull requests").IsEffectivelyVisible &&
                        SidebarTool(restoredSidebar, reopened, "用量").IsEffectivelyVisible, "a separate native window restores today's saved device preference");
                }
                finally { reopenedWindow.Close(); Close(reopened); }
                Click(settings, FindButton("ResetSidebarNavigationButton")!);
                Await(() => CountLabel(3) && FindButton("ResetSidebarNavigationButton") is null && issues.IsEffectivelyVisible,
                    "the native reset restores all optional shortcuts and hides itself");
                Require(observer.ReadSetting(key) == "0" && observer.ReadSetting("theme") == originalTheme,
                    "reset persists default navigation without changing appearance state");

                Button? FindButton(string name) => settings.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(x => x.IsEffectivelyVisible && x.Name == name);
                bool CountLabel(int value) => AutomationProperties.GetName(trigger) is { } accessible &&
                    (accessible == $"Navigation entries: {value} of 3 on" || accessible == $"导航入口：已启用 {value} / 3");
                void OpenAppearance()
                {
                    Await(() => settings.GetVisualDescendants().OfType<Button>().Any(IsAppearance), "the settings section navigation is visible");
                    Click(settings, settings.GetVisualDescendants().OfType<Button>().Single(IsAppearance));
                    Await(() => settings.GetVisualDescendants().OfType<Button>().Any(x => x.IsEffectivelyVisible &&
                        x.DataContext is SettingRowViewModel { Name: "主题" }), "the actual Appearance page displays its established theme row");
                }
            }
            finally
            {
                settings.Close();
                window.Close();
                Close(workspace);
            }
        }
        finally { directory.Delete(recursive: true); }

        static bool IsAppearance(Button control) =>
            control.IsEffectivelyVisible && control.Classes.Contains("navRow") && control.DataContext is SettingsPage { Name: "Appearance" };
        static Button SidebarTool(WorkspaceSidebar sidebar, MainWindowViewModel workspace, string route) =>
            sidebar.GetVisualDescendants().OfType<Button>()
                .Single(x => x.Command == workspace.ShowToolCommand && Equals(x.CommandParameter, route));
        static void Await(Func<bool> ready, string message)
        {
            for (var count = 0; count < 240 && !ready(); count++) Pump(20);
            Require(ready(), message);
        }
    }
}
