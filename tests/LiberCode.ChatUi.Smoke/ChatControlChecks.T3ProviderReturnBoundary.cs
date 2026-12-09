using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Helpers;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3NativeProviderReturnBoundary()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-native-provider-return-");
        // Opening the real settings form performs a readiness check. The
        // deliberately invalid inert configuration makes validation stop before
        // any provider detection/launch (even on hosts with providers installed).
        var invalidFixture = new ProviderConfiguration(LaunchArguments: "\"");
        var work = new ProviderInstanceInfo("work", ProviderDriverKind.Codex, "Work fixture", "", true, true, [], invalidFixture);
        var other = work with { InstanceId = "other", DisplayName = "Other fixture" };
        var settings = new SettingsViewModel([other, work], [other, work], new ProviderSetup(fixture.FullName),
            new ProviderSecrets(Path.Combine(fixture.FullName, "unused-fixture")), []);
        var window = new SettingsWindow { Width = 1000, Height = 740, DataContext = settings };
        var opened = new List<Uri>();
        using var inbox = new DesktopWebLinkActivation();
        ChatBrowserLink.SetLauncher(window, opened.Add);
        settings.OpenPage("Providers");
        inbox.Attach(window);
        window.Show();
        try
        {
            Pump(170);
            var row = window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                button.Classes.Contains("providerRow") && button.DataContext is SettingsProvider status &&
                status.Instance.InstanceId == work.InstanceId);
            var command = row.Command ?? throw new InvalidOperationException("Provider settings row has no native command binding.");
            Require(command.CanExecute(row.CommandParameter), "the scoped native provider command is enabled");
            command.Execute(row.CommandParameter);
            Pump(140);
            var overlay = window.FindControl<Grid>("ProviderInstanceOverlay")!;
            var name = window.FindControl<TextBox>("ProviderNameInput")!;
            Require(settings.SelectedPage?.Name == "Providers" && overlay.IsEffectivelyVisible &&
                settings.SelectedProvider?.Instance.InstanceId == work.InstanceId && name.Text == work.DisplayName &&
                !settings.IsDetectingProvider && settings.ProviderFeedback.Length > 0,
                "explicit native settings row opens exactly its local instance without an auth return " +
                $"(page {settings.SelectedPage?.Name}; overlay {overlay.IsEffectivelyVisible}; " +
                $"instance {settings.SelectedProvider?.Instance.InstanceId}; field {name.Text})");

            // Only synthetic labels: no real callback, account or token.
            foreach (var text in new[]
            {
                "t3code://app/welcome#agents:fixture", "t3code://app/settings/providers?instanceId=other&note=fixture",
                "t3code://outside.invalid/welcome", "t3code://app/welcome/../other"
            })
                inbox.Receive(new Uri(text));
            Pump(130);
            Require(window.OwnedWindows.Count == 0 && opened.Count == 0 &&
                settings.SelectedProvider?.Instance.InstanceId == work.InstanceId && name.Text == work.DisplayName,
                "neither Welcome nor selected-instance or unrecognized custom addresses becomes native authentication navigation");

            inbox.Receive(new Uri("https://outside.invalid/welcome"));
            for (var i = 0; window.OwnedWindows.Count == 0 && i < 25; i++) Pump(25);
            var review = window.OwnedWindows.Single(child => child.Name == "DesktopWebLinkReview");
            Require(review.IsVisible && opened.Count == 0 && settings.SelectedProvider?.Instance.InstanceId == work.InstanceId,
                "an unrelated HTTPS URL reaches only generic link review, never provider settings routing");
            var cancel = review.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "CancelReviewedWebLink");
            Click(review, cancel);
            Require(window.OwnedWindows.Count == 0 && opened.Count == 0 &&
                settings.SelectedProvider?.Instance.InstanceId == work.InstanceId,
                "cancelling generic review keeps the exact selected provider and launches no browser");
        }
        finally
        {
            inbox.Dispose();
            window.Close();
            Pump(100);
            fixture.Delete(recursive: true);
        }
        Console.WriteLine("Provider return boundary: exact native Settings instance, no custom auth URI navigation, generic HTTPS review only.");
    }
}
