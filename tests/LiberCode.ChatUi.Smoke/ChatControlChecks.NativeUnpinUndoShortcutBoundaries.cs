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
    // Final-only boundary: the latest native single-row notice can borrow the
    // main composer undo, but never transfers that claim to an older notice.
    internal static void NativeUnpinUndoShortcutBoundaries()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-unpin-undo-priority-fixture";
        using var folder = new TempInspectorFindDirectory();
        var path = Path.Combine(folder.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(path);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSetting("project.location:" + project, folder.Root.FullName);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var editor = store.CreateThread(project, "Fixture", "Keep writing", Selection);
        var archiveFirst = store.CreateThread(project, "Fixture", "Archive then unpin", Selection);
        var archiveLast = store.CreateThread(project, "Fixture", "Unpin then archive", Selection);
        var archiveExpiry = store.CreateThread(project, "Fixture", "Older archive at expiry", Selection);
        var pinFirst = store.CreateThread(project, "Fixture", "First pinned peer", Selection);
        var pinLast = store.CreateThread(project, "Fixture", "Second pinned peer", Selection);
        var pinExpiry = store.CreateThread(project, "Fixture", "Expiry pinned peer", Selection);
        var pinIme = store.CreateThread(project, "Fixture", "Processed key pinned peer", Selection);
        var pinHidden = store.CreateThread(project, "Fixture", "Hidden pinned peer", Selection);
        var workspace = new MainWindowViewModel(store) { ActiveThread = editor, IsSidebarOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        foreach (var pin in new[] { pinFirst, pinLast, pinExpiry, pinIme, pinHidden })
            workspace.SetPinned(workspace.Threads.Single(row => row.ThreadId == pin.ThreadId), true);
        var baseline = reader.ReadThreadUiStates();
        Require(new[] { pinFirst, pinLast, pinExpiry, pinIme, pinHidden }.All(pin => baseline[pin.ThreadId].IsPinned),
            "priority fixture starts with exact durable pinned peers");
        var window = new MainWindow { Width = 1320, Height = 1050, DataContext = workspace };
        try
        {
            window.Show(); window.Activate(); Pump(250);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var input = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            Require(window.IsActive && input.Focus() && Draft(""), "the real main composer is focused and empty");

            Type("before first pair");
            Archive(archiveFirst.ThreadId);
            var firstToken = Unpin(pinFirst.ThreadId);
            Require(BothVisible(firstToken) && Archived(archiveFirst.ThreadId) && PinState(pinFirst.ThreadId, false) &&
                Draft("before first pair"), "older archive and newer unpin offers coexist beside the independent draft");
            Undo(repeat: true);
            Require(PinState(pinFirst.ThreadId, true) && UnpinNotice() is null && Archived(archiveFirst.ThreadId) &&
                ArchiveNotice() is not null && Draft("before first pair"),
                "latest unpin consumes one physical held chord while older archive and prior draft remain unchanged");
            Undo();
            Require(Draft("") && Archived(archiveFirst.ThreadId) && ArchiveNotice() is not null,
                "next independent main-editor undo does not resurrect the older archive claim");

            // The native archive shortcut outside the main editor must remain
            // usable even when its earlier main-editor claim was superseded.
            Require(ArchiveNotice() is { } older && older.Focus() && older.IsKeyboardFocusWithin,
                "the actual remaining archive Undo button receives sidebar keyboard focus");
            PressUndo();
            WaitFor(() => !Archived(archiveFirst.ThreadId) && ArchiveNotice() is null,
                "original sidebar archive shortcut still restores its exact durable peer");
            Require(input.Focus() && Draft("") && PinState(pinFirst.ThreadId, true),
                "sidebar archive undo leaves the original conversation and pin intact");
            Console.WriteLine("native unpin shortcut boundary unpin-latest: one held claim, no editor resurrection, original sidebar archive shortcut");

            Type("before second pair");
            var secondToken = Unpin(pinLast.ThreadId);
            Archive(archiveLast.ThreadId);
            Require(BothVisible(secondToken) && PinState(pinLast.ThreadId, false) && Archived(archiveLast.ThreadId) &&
                Draft("before second pair"), "older unpin and newer archive offers coexist before the next chord");
            Undo(repeat: true);
            Require(!Archived(archiveLast.ThreadId) && ArchiveNotice() is null &&
                PinState(pinLast.ThreadId, false) && Draft("before second pair"),
                "latest archive restores only its own durable state, and held repeat does not restore older pin or edit text");
            Undo();
            Require(Draft("") && PinState(pinLast.ThreadId, false),
                "next independent main-editor undo does not resurrect the older unpin receipt");
            Console.WriteLine("native unpin shortcut boundary archive-latest: only latest peer restored and former unpin remains inert to editor undo");

            Type("before expiry pair");
            Archive(archiveExpiry.ThreadId);
            var elapsed = Stopwatch.StartNew();
            var expiryToken = Unpin(pinExpiry.ThreadId);
            Require(BothVisible(expiryToken) && Draft("before expiry pair") && Archived(archiveExpiry.ThreadId),
                "the newer expiring unpin coexists with the earlier archive");
            while (UnpinNotice() is not null && elapsed.Elapsed < TimeSpan.FromSeconds(7)) TimerSlice();
            Require(UnpinNotice() is null && elapsed.Elapsed >= TimeSpan.FromSeconds(4.5) &&
                PinState(pinExpiry.ThreadId, false) && ArchiveNotice() is not null && Archived(archiveExpiry.ThreadId),
                "actual native timer retires only the newer unpin, leaving the older explicit archive");
            Undo();
            Require(Draft("") && Archived(archiveExpiry.ThreadId) && PinState(pinExpiry.ThreadId, false),
                "expiry cannot revive the older archive in the main editor");
            Click(window, ArchiveNotice()!);
            WaitFor(() => !Archived(archiveExpiry.ThreadId) && ArchiveNotice() is null,
                "older archive's existing explicit action remains available");
            Require(input.Focus() && Draft(""), "explicit archive action preserves the original editor");
            Console.WriteLine("native unpin shortcut boundary expiry: natural timer leaves older explicit archive without reclaiming editor");

            Type("before hidden pair");
            var imeToken = Unpin(pinIme.ThreadId);
            Require(UnpinNotice()?.CommandParameter as string == imeToken && Draft("before hidden pair"),
                "new exact live pin receipt is visible before the processed-key guard");
            // A native processed IME key carrying the same physical shortcut is
            // not an actual editor Undo chord; this does not claim real IME input.
            window.KeyPress(Key.ImeProcessed, mod, PhysicalKey.Z, "z");
            window.KeyRelease(Key.ImeProcessed, mod, PhysicalKey.Z, "z");
            Pump(75);
            Require(PinState(pinIme.ThreadId, false) && UnpinNotice()?.CommandParameter as string == imeToken &&
                Draft("before hidden pair"), "processed IME key must not claim the unpin offer");
            // A processed key can release text-editor ownership. Exercise collapse
            // with an independent fresh notice, not that possibly released receipt.
            var hiddenToken = Unpin(pinHidden.ThreadId);
            Require(hiddenToken != imeToken && PinState(pinIme.ThreadId, false) &&
                UnpinNotice()?.CommandParameter as string == hiddenToken && Draft("before hidden pair"),
                "replacement after the processed key is a fresh exact visible offer before collapse");
            workspace.ToggleSidebarCommand.Execute(null);
            Pump(300);
            Require(!workspace.IsSidebarOpen && input.Focus() && Draft("before hidden pair"),
                "sidebar is actually collapsed while the original editor remains focused");
            Undo();
            Require(Draft("") && PinState(pinHidden.ThreadId, false),
                "hidden sidebar unpin notice cannot intercept the native editor undo");
            Console.WriteLine("native unpin shortcut boundary hidden-ime: processed keyboard chord and collapsed sidebar remain editor-owned");

            Require(reader.ListThreads().All(thread => thread.Turns.Count == 0) && reader.ReadComposerQueue().Count == 0 &&
                workspace.Attachments.Count == 0 && workspace.ActiveThread?.ThreadId == editor.ThreadId,
                "collision fixtures never send, queue, attach or navigate to peer conversations");
            Console.WriteLine("native unpin shortcut boundaries accepted: latest editor claim, no resurrection, original sidebar shortcut, expiry and hidden/IME guards");

            bool Draft(string text) => input.IsFocused && (input.Text ?? "") == text && workspace.ComposerText == text &&
                workspace.ActiveThread?.ThreadId == editor.ThreadId;
            bool Archived(string id) => reader.ReadThreadUiStates()[id].IsArchived;
            bool PinState(string id, bool pinned) => reader.ReadThreadUiStates()[id] == (baseline[id] with { IsPinned = pinned });
            Button? Notice(string name) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == name && button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Height > 0);
            Button? ArchiveNotice() => Notice("SidebarUndoArchive");
            Button? UnpinNotice() => Notice("SidebarUndoUnpin");
            bool BothVisible(string token) => ArchiveNotice() is not null && UnpinNotice()?.CommandParameter as string == token;
            void Type(string text)
            {
                Require(input.Focus() && Draft(""), "prior editor step completed before a new isolated draft edit");
                window.KeyTextInput(text); Pump(120);
                Require(Draft(text), "actual native keyboard input records the new independent editor edit");
            }
            void Archive(string id)
            {
                Require(reader.GetThread(id) is { ProjectId: project } && (!reader.ReadThreadUiStates().TryGetValue(id, out var prior) || !prior.IsArchived), "the requested archive peer starts active");
                var row = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow data && data.Thread.ThreadId == id);
                var point = Center(row, window);
                window.MouseMove(point); window.MouseDown(point, MouseButton.Right); window.MouseUp(point, MouseButton.Right);
                Pump(130);
                var menu = window.OpenedPopups.Select(popup => popup.Child).OfType<ContextMenu>().Single(menu => menu.IsOpen);
                var archive = menu.Items.OfType<MenuItem>().Single(item => item.Header is "归档" or "Archive");
                Require(archive.Focus(), "the real native archive menu owns keyboard focus");
                var host = TopLevel.GetTopLevel(archive)!;
                host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                Pump(160);
                var confirm = window.OwnedWindows.Single(dialog => dialog.IsVisible);
                Click(confirm, confirm.GetVisualDescendants().OfType<Button>().Single(item => item.IsDefault), 240);
                WaitFor(() => Archived(id) && ArchiveNotice() is not null, "confirmed physical archive presents its durable notice");
                Require(input.Focus() && workspace.ActiveThread?.ThreadId == editor.ThreadId,
                    "archive peer leaves the original main conversation focused");
            }
            string Unpin(string id)
            {
                Require(PinState(id, true), "exact durable prior pin survives before physical unpin");
                Button? action = null;
                WaitFor(() => (action = sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("unpinAction") &&
                    button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                    button.DataContext is ThreadRow data && data.Thread.ThreadId == id)) is not null,
                    "the actual pinned peer has a rendered unpin action");
                Click(window, action!);
                WaitFor(() => PinState(id, false) && UnpinNotice()?.CommandParameter is string,
                    "physical unpin presents the exact live receipt");
                Require(input.Focus() && workspace.ActiveThread?.ThreadId == editor.ThreadId,
                    "unpin peer leaves the original main conversation focused");
                return (string)UnpinNotice()!.CommandParameter!;
            }
            void Undo(bool repeat = false)
            {
                Require(input.IsKeyboardFocusWithin, "physical Mod+Z originates in the real main editor");
                PressUndo(repeat);
            }
            void PressUndo(bool repeat = false)
            {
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

        static void TimerSlice()
        {
            // Same real native dispatcher loop as the accepted expiry fixture.
            using var wake = new CancellationTokenSource(TimeSpan.FromMilliseconds(32));
            Avalonia.Threading.Dispatcher.UIThread.MainLoop(wake.Token);
            Pump(1);
        }
    }
}
