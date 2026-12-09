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
    private static void LocalDevicePairing()
    {
        var dir = Directory.CreateTempSubdirectory("libercode-pairing-ui-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(dir.FullName, "fixture.db"));
            store.WriteSetting("project.location:fixture", dir.FullName);
            var selected = store.CreateThread("fixture", "Pairing project", "Selected conversation", Selection);
            var other = store.CreateThread("fixture", "Pairing project", "Other conversation", Selection);
            var workspace = new MainWindowViewModel(store) { ActiveThread = selected };
            workspace.Settings.OpenPage("Providers");
            var pairing = workspace.Settings.DevicePairing;
            var window = new SettingsWindow { DataContext = workspace.Settings, Width = 920, Height = 880 };
            window.Show();
            try
            {
                Pump(260);
                T Control<T>(string name) where T : Control =>
                    window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name && control.IsEffectivelyVisible);
                void Press(string name)
                {
                    var action = Control<Button>(name);
                    action.BringIntoView();
                    Pump(100);
                    Require(action.Focus(), $"focus pairing Settings control {name}");
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    for (var attempt = 0; pairing.GuestBusy && attempt < 100; attempt++) Pump(25);
                    Pump(125);
                    Require(!pairing.GuestBusy, $"pairing action {name} completes");
                }

                Require(!pairing.Sharing && pairing.Invitation.Length == 0, "opening settings starts no sharing");
                Require(!pairing.GuestProjectEnabled, "saved projects default to no guest permission");
                Press("ReviewLocalShare");
                Require(!Control<CheckBox>("ApproveLocalShare").IsEnabled && !Control<Button>("StartLocalShare").IsEnabled,
                    "reviewing text without project admission cannot generate an invitation");
                Press("EnableLocalGuestProject");
                Require(pairing.GuestProjectEnabled && !pairing.Sharing, "project consent alone starts no network listener");
                Press("ReviewLocalShare");
                Require(pairing.Reviewing && pairing.ReviewLabel.Contains("Selected conversation", StringComparison.Ordinal) &&
                    !Control<Button>("StartLocalShare").IsEnabled && pairing.Invitation.Length == 0,
                    "explicit review targets the exact selected conversation without opening the listener");
                Control<TextBox>("ShareDeviceId").Text = "temp-device";
                Control<TextBox>("ShareExcerpt").Text = "Only this fixture sentence is shared.";
                Control<CheckBox>("ApproveLocalShare").IsChecked = true;
                Pump(70);
                Control<TextBox>("ShareExcerpt").Text = "Edited after applying approval.";
                Pump(70);
                Require(!Control<Button>("StartLocalShare").IsEnabled, "changing the excerpt invalidates approval");
                workspace.ActiveThread = other;
                Pump(70);
                Require(!pairing.Reviewing && !pairing.Sharing, "switching thread clears unissued review");

                workspace.ActiveThread = selected;
                Press("ReviewLocalShare");
                Control<TextBox>("ShareDeviceId").Text = "temp-device";
                Control<TextBox>("ShareExcerpt").Text = "Exactly this excerpt.";
                Control<CheckBox>("ApproveLocalShare").IsChecked = true;
                Pump(70);
                Press("StartLocalShare");
                var invite = Control<TextBox>("LocalShareInvitation").Text;
                Require(pairing.Sharing && !string.IsNullOrEmpty(invite), "confirmed Settings action creates a TLS loopback invitation");
                Control<TextBox>("LocalInviteInput").Text = invite!.Replace(selected.ThreadId, other.ThreadId, StringComparison.Ordinal);
                Press("AcceptLocalInvite");
                Require(pairing.ReceivedExcerpt.Length == 0 && !pairing.CanReconnect,
                    "wrong thread cannot consume or read the exact local invite");
                Control<TextBox>("LocalInviteInput").Text = invite;
                Press("AcceptLocalInvite");
                Require(pairing.CanReconnect && pairing.ReceivedExcerpt == "Exactly this excerpt." &&
                    Control<SelectableTextBlock>("ReceivedLocalExcerpt").Text == "Exactly this excerpt.",
                    "the real Settings entry redeems once over pinned TLS and displays only approved plain text");
                Press("ReconnectLocalShare");
                Require(pairing.CanReconnect && pairing.ReceivedExcerpt == "Exactly this excerpt.",
                    "valid credential reauthenticates across new loopback connections");
                Press("RevokeLocalShare");
                Require(!pairing.Sharing && pairing.Invitation.Length == 0, "explicit revocation closes the host");
                Press("ReconnectLocalShare");
                Require(pairing.ReceivedExcerpt.Length == 0, "revoked host can never return its earlier read projection");
                Control<TextBox>("LocalInviteInput").Text = invite;
                Press("AcceptLocalInvite");
                Require(!pairing.CanReconnect && pairing.ReceivedExcerpt.Length == 0, "old challenge cannot pair after revocation");

                Press("ReviewLocalShare");
                Control<TextBox>("ShareDeviceId").Text = "temp-device";
                Control<TextBox>("ShareExcerpt").Text = "Second verified scope.";
                Control<CheckBox>("ApproveLocalShare").IsChecked = true;
                Pump(70);
                Press("StartLocalShare");
                var secondInvite = Control<TextBox>("LocalShareInvitation").Text;
                Control<TextBox>("LocalInviteInput").Text = secondInvite;
                Press("AcceptLocalInvite");
                Require(pairing.CanReconnect && pairing.ReceivedExcerpt == "Second verified scope.",
                    "a new explicit one-session guest can connect");
                Press("DisableLocalGuestProject");
                Require(!pairing.GuestProjectEnabled && !pairing.Sharing, "project-wide disable revokes the active share");
                Press("EnableLocalGuestProject");
                Press("ReconnectLocalShare");
                Require(pairing.ReceivedExcerpt.Length == 0, "re-enabling a project never revives the old credential");
                Control<TextBox>("LocalInviteInput").Text = secondInvite;
                Press("AcceptLocalInvite");
                Require(!pairing.CanReconnect && pairing.ReceivedExcerpt.Length == 0, "old project invitation cannot be reused");

            }
            finally
            {
                window.Close();
                workspace.GetType().GetMethod("CloseOrchestration", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(workspace, null);
                Pump(125);
            }
        }
        finally { dir.Delete(recursive: true); }
        Console.WriteLine("Settings pairing: exact preview, approval, pinned TLS, read-only reconnect and explicit revoke.");
    }
}
