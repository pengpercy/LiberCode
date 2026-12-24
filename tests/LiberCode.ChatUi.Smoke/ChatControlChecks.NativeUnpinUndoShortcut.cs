using System.Diagnostics;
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
    internal static void NativeUnpinUndoShortcut()
    {
        // Frozen showThreadUndoNotice.test.ts:50: actual Unpinned notice owns
        // Mod+Z until text input, and a replacement claim reacquires it.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-unpin-editor-undo-fixture";
        using var folder = new TempInspectorFindDirectory();
        var path = Path.Combine(folder.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(path);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSetting("project.location:" + project, folder.Root.FullName);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var owner = store.CreateThread(project, "Fixture", "Keep writing", Selection);
        var first = store.CreateThread(project, "Fixture", "First pinned peer", Selection);
        var second = store.CreateThread(project, "Fixture", "Second pinned peer", Selection);
        var third = store.CreateThread(project, "Fixture", "Third pinned peer", Selection);
        var workspace = new MainWindowViewModel(store) { ActiveThread = owner, IsSidebarOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        foreach (var peer in new[] { first, second, third })
            workspace.SetPinned(workspace.Threads.Single(row => row.ThreadId == peer.ThreadId), true);
        var baseline = reader.ReadThreadUiStates();
        Require(baseline[first.ThreadId].IsPinned && baseline[second.ThreadId].IsPinned && baseline[third.ThreadId].IsPinned,
            "local fixture begins with three durable exact pinned peers");
        var window = new MainWindow { Width = 1320, Height = 850, DataContext = workspace };
        try
        {
            window.Show(); window.Activate(); Pump(250);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var input = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Require(window.IsActive && input.Focus() && input.IsFocused && string.IsNullOrEmpty(input.Text),
                "the native selected conversation's actual empty composer is focused");
            window.KeyTextInput("before");
            Pump(120);
            var token1 = Unpin(first.ThreadId);
            Require(Draft("before") && PinState(first.ThreadId, false) && Notice()?.CommandParameter as string == token1,
                "real unpin offers its own visible token, retaining the independent prior native edit");
            Console.WriteLine("native unpin shortcut preflight: visible exact durable Unpinned token and independent prior editor text");
            Undo(repeat: true);
            var firstClaim = PinState(first.ThreadId, true) && Notice() is null && Draft("before");
            var firstOld = PinState(first.ThreadId, false) && Notice()?.CommandParameter as string == token1 && Draft("");
            Require(firstClaim || firstOld,
                "first native Undo must either restore only the exact pin or expose actual old editor-undo routing");
            Console.WriteLine($"native unpin shortcut first observed: claimed={firstClaim}, fellThroughToEditor={firstOld}");
            if (firstClaim)
            {
                Undo();
                Require(Draft(""), "next independent hotkey restores the preceding native text edit");
            }
            else ExplicitUndo(first.ThreadId, token1);

            var token2 = Unpin(second.ThreadId);
            window.KeyTextInput("typed after unpin");
            Pump(120);
            Require(Draft("typed after unpin"), "real typed text after notice owns the current draft");
            Undo();
            Require(PinState(second.ThreadId, false) && Notice()?.CommandParameter as string == token2 && Draft(""),
                "typing releases shortcut to editor Undo while keeping the explicit notice");
            Console.WriteLine("native unpin shortcut release preflight: physical typing and editor Undo preserve the unpinned peer and notice");

            var token3 = Unpin(third.ThreadId);
            Require(token3 != token2 && PinState(second.ThreadId, false) && Notice()?.CommandParameter as string == token3,
                "a fresh unpin replaces only the prior visible receipt");
            Undo();
            var nextClaim = PinState(third.ThreadId, true) && Notice() is null && PinState(second.ThreadId, false) && Draft("");
            var nextOld = PinState(third.ThreadId, false) && Notice()?.CommandParameter as string == token3 &&
                PinState(second.ThreadId, false) && Draft("");
            Require(nextClaim || nextOld, "replacement claim must either restore its peer or expose old no-op routing");
            Console.WriteLine($"native unpin shortcut replacement observed: claimed={nextClaim}, remainedUnpinned={nextOld}");
            if (nextOld) ExplicitUndo(third.ThreadId, token3);
            // Expiry remains authoritative; no timer or token is simulated.
            window.KeyTextInput("expiry draft");
            Pump(120);
            var expires = Stopwatch.StartNew();
            _ = Unpin(first.ThreadId);
            while (Notice() is not null && expires.Elapsed < TimeSpan.FromSeconds(7))
            {
                // Same real dispatcher-timer pump as NativeSidebarUnpinExpiry.
                // The headless render pump doesn't drive DispatcherTimers.
                using var wake = new CancellationTokenSource(TimeSpan.FromMilliseconds(32));
                Avalonia.Threading.Dispatcher.UIThread.MainLoop(wake.Token);
                Pump(1);
            }
            Require(Notice() is null && expires.Elapsed >= TimeSpan.FromSeconds(4.5) &&
                PinState(first.ThreadId, false) && Draft("expiry draft"),
                "the actual expired native offer retires without restoring the pin or altering text");
            Undo();
            Require(Draft("") && PinState(first.ThreadId, false) && PinState(second.ThreadId, false) && PinState(third.ThreadId, true),
                "after expiry physical editor Undo cannot restore a retired sidebar pin");
            Require(reader.ListThreads().All(t => t.Turns.Count == 0) && reader.ReadComposerQueue().Count == 0 &&
                workspace.Attachments.Count == 0 && workspace.ActiveThread?.ThreadId == owner.ThreadId,
                "no send, queue, attachment or conversation navigation was performed");
            Console.WriteLine("native unpin shortcut expiry preflight: existing explicit Undo and natural expiry retain exact durable ownership");
            Require(firstClaim && nextClaim,
                "native unpin shortcut red: visible Unpinned notice must own Mod+Z before the main editor, and a fresh notice must reacquire it");
            Console.WriteLine("native unpin shortcut accepted: prior draft, held key, typing release, replacement and expiry");

            bool Draft(string text) => input.IsFocused && (input.Text ?? "") == text && workspace.ComposerText == text &&
                workspace.ActiveThread?.ThreadId == owner.ThreadId;
            bool PinState(string id, bool pinned) => reader.ReadThreadUiStates()[id] == (baseline[id] with { IsPinned = pinned });
            Button? Notice() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "SidebarUndoUnpin" && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                button.Bounds.Height > 0);
            string Unpin(string id)
            {
                Require(PinState(id, true), "exact durable prior pin survives before physical unpin");
                Button? action = null;
                WaitFor(() => (action = sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("unpinAction") &&
                    button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == id)) is not null,
                    "the actual pinned peer has a rendered unpin action");
                Click(window, action!);
                WaitFor(() => PinState(id, false) && Notice()?.CommandParameter is string,
                    "physical pinned peer unpin changes exact durable pin state and offers token");
                Require(input.Focus() && input.IsFocused && workspace.ActiveThread?.ThreadId == owner.ThreadId,
                    "unpin leaves the actual original conversation editor available");
                return (string)Notice()!.CommandParameter!;
            }
            void ExplicitUndo(string id, string token)
            {
                var button = Notice();
                Require(button?.CommandParameter as string == token, "existing mounted button still owns the same token");
                Click(window, button!);
                WaitFor(() => PinState(id, true) && Notice() is null, "explicit physical Undo restores the exact pin");
                Require(input.Focus() && Draft(""), "explicit sidebar action preserves the original focused draft");
            }
            void Undo(bool repeat = false)
            {
                Require(input.IsKeyboardFocusWithin, "physical Mod+Z originates in the main editor");
                window.KeyPress(Key.Z, mod, PhysicalKey.Z, "z");
                if (repeat) window.KeyPress(Key.Z, mod, PhysicalKey.Z, "z");
                window.KeyRelease(Key.Z, mod, PhysicalKey.Z, "z");
                Pump(180);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
        }
    }
}
