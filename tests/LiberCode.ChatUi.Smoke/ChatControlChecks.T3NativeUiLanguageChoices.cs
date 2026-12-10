using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeUiLanguageChoices()
    {
        var uiText = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var preference = uiText.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var set = uiText.GetMethod("SetLanguage")!;
        var originalPreference = (string)preference.GetValue(null)!;
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var settings = new SettingsWindow { DataContext = workspace.Settings, Width = 880, Height = 650 };
        try
        {
            workspace.Settings.OpenPage("General");
            settings.Show();
            Pump(200);

            // The workspace is in-memory; commands affect only this Headless
            // process's localized resources and never change the OS culture.
            Choose("English");
            Verify("English", "Language", "General", "System");
            Choose("简体中文");
            Verify("简体中文", "语言", "通用", "跟随系统");

            Require(CultureInfo.CurrentCulture.Equals(culture) && CultureInfo.CurrentUICulture.Equals(uiCulture),
                "switching the fixed UI catalog does not set the system or formatting preferences");
        }
        finally
        {
            if (settings.IsVisible) settings.Close();
            set.Invoke(null, [originalPreference]);
        }

        Button Trigger() => settings.GetVisualDescendants().OfType<Button>().Single(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("dropdownTrigger") &&
            button.DataContext is SettingRowViewModel { Name: "语言" });

        SettingsMenuOption[] Items() => ((MenuFlyout)Trigger().Flyout!).ItemsSource!.Cast<SettingsMenuOption>().ToArray();

        void Choose(string value)
        {
            var option = Items().Single(item => item.Value == value);
            option.Owner!.ChooseOptionCommand.Execute(option.Value);
            Pump(150);
        }

        void Verify(string value, string label, string heading, string systemLabel)
        {
            var trigger = Trigger();
            var entries = Items();
            Require(entries.Select(item => item.Value).SequenceEqual(["简体中文", "English", "跟随系统"]) &&
                entries.Select(item => item.Label).SequenceEqual(["简体中文", "English", systemLabel]) &&
                entries.Where(item => item.IsSelected).Select(item => item.Value).SequenceEqual([value]),
                $"native language flyout for {value}: {string.Join(", ", entries.Select(item => $"{item.Value}={item.Label}/{item.IsSelected}"))}");
            Require(AutomationProperties.GetName(trigger) == label && workspace.Settings.SelectedPage?.Heading == heading &&
                Application.Current!.Resources.TryGetResource("ui:语言", null, out var resource) && Equals(resource, label),
                "the visible General settings, accessible name, and in-memory UI resource reflect the selected catalog");
        }
    }
}
