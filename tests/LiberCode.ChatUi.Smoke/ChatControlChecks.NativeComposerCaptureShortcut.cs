using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Local Linux capture shortcut only. The configured capture command is a
    // disposable synthetic PNG recorder, never a screen/mic/camera/transport.
    internal static void NativeComposerCaptureShortcut()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string setting = "keybindings:composer.captureScreenshot", project = "native-capture-shortcut";
        const string draft = "Keep this exact unsent main draft.", peerDraft = "Keep this peer draft.";
        Require(OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1", "isolated capture fixture");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout").FullName;
        var spool = fixture.Root.CreateSubdirectory("capture-spool").FullName;
        var executable = Path.Combine(fixture.Root.FullName, "synthetic-capture");
        File.WriteAllText(executable, """
            #!/bin/sh
            [ "$1 $2" = '--area --file' ] || exit 1
            printf x >> "$0.calls"
            cp "$0.png" "$3"
            """);
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllBytes(executable + ".png", Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg=="));
        var database = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSettings([("project.location:" + project, checkout), ("providers.configured", "[]"),
            ("providers.enableUpdateChecks", "false")]);
        var parent = store.CreateThread(project, "Fixture", "Capture parent", Selection);
        var other = store.CreateThread(project, "Fixture", "Independent peer", Selection);
        var child = store.CreateLocalSideChat(parent.ThreadId, project, "Side owner", Selection,
            parent.RuntimeMode, parent.InteractionMode)!;
        Require(child is not null, "actual local side fixture owner");
        store.WriteComposerDraft(parent.ThreadId, draft);
        store.WriteComposerDraft(other.ThreadId, peerDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var workspace = new MainWindowViewModel(store) { ActiveThread = store.GetThread(parent.ThreadId), IsTerminalOpen = false, IsRightPanelOpen = false, IsSidebarOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
        typeof(MainWindowViewModel).GetMethod("ConfigureComposerMedia", hidden)!.Invoke(workspace,
            [new ComposerMediaCapture(new(Screenshot: executable), spool)]);
        Require(workspace.Providers.Count == 0, "no provider or network admission");
        var main = new MainWindow { Width = 1360, Height = 900, DataContext = workspace };
        main.Show(); main.Activate();
        try
        {
            var composer = main.FindControl<Composer>("ChatComposer")!;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var sidebar = main.FindControl<WorkspaceSidebar>("Sidebar")!;
            var inspector = main.FindControl<RightPanelTabs>("Inspector")!;
            WaitFor(() => main.IsActive && workspace.ActiveThread?.ThreadId == parent.ThreadId &&
                editor.Text == draft && editor.IsEffectivelyVisible, "actual main composer and persisted draft");
            Press(editor, main);
            WaitFor(() => editor.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), editor),
                "actual initial main editor focus");
            Digit(main, Key.D2, PhysicalKey.Digit2, "@");
            Pump(160);
            Require(Calls() == 0 && workspace.Attachments.Count == 0 && observer.ReadSetting(setting) is null && Durable(),
                "unset opt-in means the actual capture chord has no effect by default");
            var settingsWindow = OpenSettings();
            // SettingsPage's compiled DataTemplate owns the namescope; the
            // independent window's FindControl cannot find its nested names.
            WaitFor(() => KnownKeybindingRecorder(settingsWindow) is not null,
                "actual existing visible palette recorder proves owned Keybindings template mounted");
            Require(ReferenceEquals(settingsWindow.DataContext, workspace.Settings) && Calls() == 0 &&
                observer.ReadSetting(setting) is null && Durable(), "actual existing Keybindings and exact owner before missing-card test");
            var captureCandidates = settingsWindow.GetVisualDescendants().OfType<Button>()
                .Where(button => button.Name == "RecordComposerCaptureShortcut").ToArray();
            var recorder = captureCandidates.SingleOrDefault();
            Console.WriteLine("native capture shortcut preflight: actual local owner and draft, synthetic capture backend untouched, real owned Settings Keybindings open");
            Console.WriteLine($"native capture shortcut actual template: existing palette recorder visible, capture visual count={captureCandidates.Length}");
            if (recorder is null || !recorder.IsEffectivelyVisible)
                ReportKeybindingTemplate(settingsWindow);
            if (recorder is null)
                Console.WriteLine("native capture shortcut old outcome: real Keybindings has no local capture shortcut recorder");
            Require(recorder is { IsEffectivelyVisible: true }, "native capture shortcut red: real Settings must offer opt-in recorder");
            var manual = NamedSetting<TextBox>(settingsWindow, "ComposerCaptureShortcutManual");
            var save = NamedSetting<Button>(settingsWindow, "SaveComposerCaptureShortcut");
            var keycaps = NamedSetting<ItemsControl>(settingsWindow, "ComposerCaptureKeycaps");
            var disable = NamedSetting<Button>(settingsWindow, "DisableComposerCaptureShortcut");
            var idleContent = recorder!.Content;
            Require(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(recorder)) && recorder.IsEffectivelyVisible &&
                manual.IsEffectivelyVisible && observer.ReadSetting(setting) is null && Calls() == 0,
                "actual accessible recorder and manual fallback before any binding or capture");
            Press(recorder, settingsWindow);
            WaitFor(() => recorder.IsFocused && !Equals(recorder.Content, idleContent),
                "physical recorder click enters actual recording");
            settingsWindow.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            settingsWindow.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            WaitFor(() => Equals(recorder.Content, idleContent), "physical Escape cancels recorder");
            Require(observer.ReadSetting(setting) is null && Calls() == 0 && Durable(), "cancel never binds or captures");

            // Invalid/non-digit bindings never acquire capture authority.
            EnterManual("Ctrl+Shift+0");
            Press(save, settingsWindow);
            Pump(100);
            Require(observer.ReadSetting(setting) is null && !keycaps.GetVisualDescendants().OfType<TextBlock>()
                .Any(item => item.IsEffectivelyVisible) && Calls() == 0 && Durable(),
                "actual invalid manual chord refuses without persisting or capturing");
            // Both literal upstream hint formats are exercised through the
            // real manual input and independent SQLite plus painted keycaps.
            Manual("Press <Shift><Control>2", "ctrl+shift+2", "2");
            Manual("Ctrl+Shift+8", "ctrl+shift+8", "8");
            Press(recorder, settingsWindow);
            WaitFor(() => recorder.IsFocused && !Equals(recorder.Content, idleContent), "actual recorder reopens");
            Digit(settingsWindow, Key.D2, PhysicalKey.Digit2, "@");
            WaitFor(() => observer.ReadSetting(setting) == "ctrl+shift+2" && Keycaps("2") &&
                AutomationProperties.GetName(recorder)?.Contains("Ctrl+Shift+2", StringComparison.Ordinal) == true,
                "actual recording persists exact chord, individual keycaps and current accessible label");
            Require(Calls() == 0 && workspace.Attachments.Count == 0 && Durable(), "recording does not capture");

            // Even the same chord delivered to the separate settings editor
            // cannot invoke the main composer's capture command.
            var search = settingsWindow.FindControl<TextBox>("SettingsSearch")!;
            Press(search, settingsWindow);
            WaitFor(() => search.IsFocused && ReferenceEquals(settingsWindow.FocusManager?.GetFocusedElement(), search),
                "actual independent Settings search owns focus");
            Digit(settingsWindow, Key.D2, PhysicalKey.Digit2, "@");
            Pump(150);
            Require(Calls() == 0 && Durable(), "Settings focus does not trigger capture");
            settingsWindow.Close(); main.Activate();
            WaitFor(() => !workspace.IsSettingsOpen && main.IsActive, "real Settings closed");

            Press(editor, main);
            WaitFor(() => editor.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), editor),
                "actual focused original composer after Settings");
            var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single(item => item.IsEffectivelyVisible);
            presenter.PreeditText = "未提交";
            try
            {
                Digit(main, Key.D2, PhysicalKey.Digit2, "@");
                Pump(100);
                Require(Calls() == 0 && presenter.PreeditText == "未提交" && Durable(),
                    "synthetic native IME preedit retains input without accessing capture");
            }
            finally { presenter.PreeditText = ""; }
            // Keep the physical key held through a finished synthetic
            // attachment operation: repeat must not initiate another capture.
            main.KeyPress(Key.D2, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Digit2, "@");
            WaitFor(() => Calls() == 1 && workspace.Attachments.Count == 1 && !workspace.IsComposerMediaActive,
                "actual explicit main composer chord imports only one synthetic PNG through existing attachment path");
            main.KeyPress(Key.D2, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Digit2, "@");
            Pump(160);
            Require(Calls() == 1 && workspace.Attachments.Count == 1 && workspace.Attachments[0].MimeType == "image/png" &&
                Durable(), "held repeat cannot import another capture or send any message");
            // The original digit remains down while both Ctrl keys are
            // observed, one Ctrl releases and actual modifiers are released
            // and re-pressed. These are not a second physical digit press.
            const RawInputModifiers CaptureModifiers = RawInputModifiers.Control | RawInputModifiers.Shift;
            main.KeyPress(Key.LeftCtrl, CaptureModifiers, PhysicalKey.ControlLeft, null);
            main.KeyPress(Key.RightCtrl, CaptureModifiers, PhysicalKey.ControlRight, null);
            main.KeyRelease(Key.LeftCtrl, CaptureModifiers, PhysicalKey.ControlLeft, null);
            main.KeyPress(Key.D2, CaptureModifiers, PhysicalKey.Digit2, "@");
            Pump(150);
            Require(Calls() == 1 && Durable(), "releasing one Ctrl while the other remains held never re-arms digit");
            main.KeyRelease(Key.RightCtrl, RawInputModifiers.Shift, PhysicalKey.ControlRight, null);
            main.KeyRelease(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
            main.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
            main.KeyPress(Key.LeftShift, CaptureModifiers, PhysicalKey.ShiftLeft, null);
            main.KeyPress(Key.D2, CaptureModifiers, PhysicalKey.Digit2, "@");
            Pump(160);
            Require(Calls() == 1 && workspace.Attachments.Count == 1 && Durable(),
                "releasing and re-pressing modifier keys while original digit remains held cannot repeat capture");

            // Keep the latch held through the actual side focus transition.
            workspace.OpenRelatedThreadCommand.Execute(workspace.Threads.Single(thread => thread.ThreadId == child.ThreadId));
            var side = inspector.FindControl<TextBox>("SideReplyInput")!;
            var panes = main.FindControl<Grid>("PaneGrid")!;
            // This fixture has a fresh profile, 1360-DIP main width, default
            // 256-DIP sidebar and 540-DIP inspector with ample conversation
            // clearance. Visibility starts during the 220ms pane animation;
            // wait for the actual installed final side column before measuring.
            WaitFor(() => workspace.IsSideThreadTab && workspace.SideThread?.ThreadId == child.ThreadId &&
                side.IsEffectivelyVisible && panes.ColumnDefinitions[2].Width.IsAbsolute &&
                panes.ColumnDefinitions[2].Width.Value == 540 &&
                inspector.IsMeasureValid && inspector.IsArrangeValid && side.IsMeasureValid && side.IsArrangeValid,
                "actual separate local side editor mounted at the final native inspector width");
            Console.WriteLine($"native capture shortcut side pane settled: right={panes.ColumnDefinitions[2].Width.Value}, side={side.Bounds}");
            Press(side, main);
            WaitFor(() => side.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), side), "actual side keyboard focus");
            main.KeyPress(Key.D2, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Digit2, "@");
            Pump(150);
            Require(Calls() == 1 && workspace.Attachments.Count == 1 && string.IsNullOrEmpty(side.Text) &&
                Durable(), "matching held chord in side editor cannot access main capture");
            // Refocusing does not re-arm a still-held chord.
            Press(editor, main);
            WaitFor(() => editor.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), editor),
                "actual main refocus while original digit remains held");
            main.KeyPress(Key.D2, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Digit2, "@");
            Pump(160);
            Require(Calls() == 1 && workspace.Attachments.Count == 1 && Durable(),
                "refocusing main without a physical release cannot repeat capture");
            // Release through the actual other focus lane, then a fresh physical press
            // must successfully capture again. Duplicate PNG imports dedupe by design.
            Press(side, main);
            WaitFor(() => side.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), side),
                "side owns real digit release");
            main.KeyRelease(Key.D2, CaptureModifiers, PhysicalKey.Digit2, "@");
            main.KeyRelease(Key.LeftShift, RawInputModifiers.Control, PhysicalKey.ShiftLeft, null);
            main.KeyRelease(Key.LeftCtrl, RawInputModifiers.None, PhysicalKey.ControlLeft, null);
            Press(editor, main);
            WaitFor(() => editor.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), editor),
                "main owns fresh physical chord");
            Digit(main, Key.D2, PhysicalKey.Digit2, "@");
            WaitFor(() => Calls() == 2 && !workspace.IsComposerMediaActive && !workspace.IsAttachmentImporting,
                "fresh physical chord after side-lane release accesses existing capture exactly once");
            Require(workspace.Attachments.Count == 1 && workspace.Attachments[0].MimeType == "image/png" && Durable(),
                "second actual capture deduplicates the same PNG and preserves exact draft");

            settingsWindow = OpenSettings();
            disable = NamedSetting<Button>(settingsWindow, "DisableComposerCaptureShortcut");
            Press(disable, settingsWindow);
            WaitFor(() => observer.ReadSetting(setting) == "off", "actual disable persists off");
            settingsWindow.Close(); main.Activate();
            WaitFor(() => !workspace.IsSettingsOpen && main.IsActive, "actual Settings close after disable");
            Press(editor, main);
            WaitFor(() => editor.IsFocused && ReferenceEquals(main.FocusManager?.GetFocusedElement(), editor), "main editor focus after disable");
            Digit(main, Key.D2, PhysicalKey.Digit2, "@");
            Pump(150);
            Require(Calls() == 2 && workspace.Attachments.Count == 1 && Durable() &&
                !Directory.EnumerateFileSystemEntries(spool).Any(), "off is inert, synthetic private capture spool cleaned, local drafts preserved");
            Console.WriteLine("native capture shortcut accepted: actual recorder cancel/manual angle and plus keycaps, opt-in physical exact digit hold/release capture, Settings/side/IME/off refusal, synthetic PNG and no dispatch");

            SettingsWindow OpenSettings()
            {
                workspace.Settings.OpenPage("Keybindings");
                var settingsButton = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, workspace.ToggleSettingsCommand));
                Press(settingsButton, main);
                SettingsWindow? popup = null;
                WaitFor(() => workspace.IsSettingsOpen && (popup = main.OwnedWindows.OfType<SettingsWindow>()
                    .SingleOrDefault(item => item.IsVisible)) is { IsActive: true }, "real footer opens owned Keybindings Settings");
                popup!.Activate();
                return popup;
            }

            bool Keycaps(string digit) => keycaps.GetVisualDescendants().OfType<TextBlock>()
                .Where(item => item.IsEffectivelyVisible).Select(item => item.Text).SequenceEqual(["Ctrl", "⇧", digit]);
            void EnterManual(string text)
            {
                Press(manual, settingsWindow);
                WaitFor(() => manual.IsFocused && ReferenceEquals(settingsWindow.FocusManager?.GetFocusedElement(), manual),
                    "physical manual shortcut input focus");
                settingsWindow.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                settingsWindow.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                settingsWindow.KeyTextInput(text);
                WaitFor(() => manual.Text == text, "actual manual text entered");
            }
            void Manual(string text, string stored, string digit)
            {
                EnterManual(text);
                Press(save, settingsWindow);
                WaitFor(() => observer.ReadSetting(setting) == stored && Keycaps(digit),
                    "actual manual save persists exact chord and separate shared keycap labels");
                Require(Calls() == 0 && Durable(), "manual shortcut configuration does not capture");
            }
            int Calls() => File.Exists(executable + ".calls") ? File.ReadAllText(executable + ".calls").Length : 0;
            bool Durable() => workspace.ActiveThread?.ThreadId == parent.ThreadId &&
                editor.Text == draft && workspace.ComposerText == draft && observer.ReadComposerDraft(parent.ThreadId) == draft &&
                observer.ReadComposerDraft(other.ThreadId) == peerDraft && observer.ListThreads().All(thread => thread.Turns.Count == 0) &&
                observer.ReadComposerQueue().Count == 0;
        }
        finally
        {
            foreach (var owned in main.OwnedWindows.OfType<SettingsWindow>().ToArray()) owned.Close();
            main.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
        }

        static Button? KnownKeybindingRecorder(SettingsWindow host) =>
            host.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "RecordPaletteShortcut" && button.IsEffectivelyVisible &&
                button.DataContext is SettingRowViewModel && ReferenceEquals(TopLevel.GetTopLevel(button), host));

        static T NamedSetting<T>(SettingsWindow host, string name) where T : Control
        {
            var matches = host.GetVisualDescendants().OfType<T>().Where(control =>
                control.Name == name && ReferenceEquals(TopLevel.GetTopLevel(control), host)).ToArray();
            if (matches.Length != 1 || !matches[0].IsEffectivelyVisible) ReportKeybindingTemplate(host);
            Require(matches is [ { IsEffectivelyVisible: true } ], $"unique actual visible Settings template control {name}");
            return matches[0];
        }

        static void ReportKeybindingTemplate(SettingsWindow host)
        {
            foreach (var control in host.GetVisualDescendants().OfType<Control>().Where(control =>
                control.Name is { } name && (name.StartsWith("Record", StringComparison.Ordinal) ||
                    name.StartsWith("ComposerCapture", StringComparison.Ordinal) ||
                    name.StartsWith("SaveComposerCapture", StringComparison.Ordinal) ||
                    name.StartsWith("DisableComposerCapture", StringComparison.Ordinal))))
                Console.WriteLine($"native capture shortcut template control: {control.Name} {control.GetType().Name}, " +
                    $"context={control.DataContext?.GetType().Name ?? "none"}, visible={control.IsEffectivelyVisible}, " +
                    $"owner={ReferenceEquals(TopLevel.GetTopLevel(control), host)}, bounds={control.Bounds}");
        }

        static void Digit(Window host, Key key, PhysicalKey physical, string symbol)
        {
            host.KeyPress(key, RawInputModifiers.Control | RawInputModifiers.Shift, physical, symbol);
            host.KeyRelease(key, RawInputModifiers.Control | RawInputModifiers.Shift, physical, symbol);
        }

        static void Press(Control control, Window host)
        {
            // No physical press on in-flight layout or stale pointer geometry.
            // An owned control may move as actual panes/scrolling settle.
            control.BringIntoView();
            host.MouseMove(new Point(4, 4));
            Pump(180);
            (Point TopLeft, Point BottomRight, Point Center)? last = null;
            var consecutive = 0;
            bool Owns(Point candidate) => host.IsActive && control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
                control.IsMeasureValid && control.IsArrangeValid && ReferenceEquals(TopLevel.GetTopLevel(control), host) &&
                host.InputHitTest(candidate) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));
            (Point TopLeft, Point BottomRight, Point Center)? Measure()
            {
                if (control.Bounds.Width <= 0 || control.Bounds.Height <= 0 ||
                    control.TranslatePoint(default, host) is not { } topLeft ||
                    control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), host) is not { } bottomRight ||
                    control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host) is not { } center ||
                    !Owns(center)) return null;
                return (topLeft, bottomRight, center);
            }
            for (var attempt = 0; attempt < 60; attempt++)
            {
                Pump(30);
                var measured = Measure();
                if (measured is null || measured != last)
                {
                    last = measured;
                    consecutive = 0;
                    continue;
                }
                if (++consecutive < 3) continue;
                var candidate = measured.Value.Center;
                host.MouseMove(candidate);
                Pump(80);
                if (Measure() == measured && Owns(candidate))
                {
                    // Never invoke Focus() or a command in place of this hit.
                    host.MouseDown(candidate, MouseButton.Left);
                    host.MouseUp(candidate, MouseButton.Left);
                    Pump(100);
                    return;
                }
                Console.WriteLine($"native capture shortcut measured target moved: {control.Name}, before={measured}, " +
                    $"after={Measure()}, hit={host.InputHitTest(candidate)?.GetType().Name}, owner={ReferenceEquals(TopLevel.GetTopLevel(control), host)}");
                host.MouseMove(new Point(4, 4));
                Pump(100);
                last = null;
                consecutive = 0;
            }
            Console.WriteLine($"native capture shortcut physical hit unsettled: {control.Name}, bounds={control.Bounds}, " +
                $"active={host.IsActive}, visible={control.IsEffectivelyVisible}, enabled={control.IsEffectivelyEnabled}, " +
                $"measure={control.IsMeasureValid}, arrange={control.IsArrangeValid}, owner={ReferenceEquals(TopLevel.GetTopLevel(control), host)}");
            Require(false, "same measured native control owns physical hit before and after pointer move");
        }
    }
}
