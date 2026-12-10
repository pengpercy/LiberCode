using System.Reflection;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3ConfirmationCancellationBoundary()
    {
        var unused = Path.Combine(Path.GetTempPath(), "libercode-unused-confirmation-fixture-" + Guid.NewGuid().ToString("N"));
        var model = new SettingsViewModel([], [], new ProviderSetup(unused), new ProviderSecrets(unused), []);
        var originalTheme = model.DeviceTheme;
        var first = new SettingsPage("General", "First synthetic confirmation", []);
        var second = new SettingsPage("Appearance", "Second synthetic confirmation", []);
        var pending = typeof(SettingsViewModel).GetField("_resetPage", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Require(!model.IsResetConfirmOpen && pending.GetValue(model) is null, "native reset confirmation begins idle");

        model.RequestResetCommand.Execute(first);
        Require(model.IsResetConfirmOpen && ReferenceEquals(pending.GetValue(model), first) &&
                model.ResetConfirmTitle.Contains(first.Heading, StringComparison.Ordinal),
            "the first pure request shows its own category without applying anything");
        model.CancelResetCommand.Execute(null);
        Require(!model.IsResetConfirmOpen && pending.GetValue(model) is null && model.DeviceTheme == originalTheme,
            "cancel closes directly and discards only the pending category");

        model.RequestResetCommand.Execute(second);
        Require(model.IsResetConfirmOpen && ReferenceEquals(pending.GetValue(model), second) &&
                model.ResetConfirmTitle.Contains(second.Heading, StringComparison.Ordinal) &&
                !model.ResetConfirmTitle.Contains(first.Heading, StringComparison.Ordinal),
            "the next explicit request doesn't reuse the cancelled category");
        model.CancelResetCommand.Execute(null);
        Require(!model.IsResetConfirmOpen && pending.GetValue(model) is null && model.DeviceTheme == originalTheme,
            "closing again remains inert");
    }
}
