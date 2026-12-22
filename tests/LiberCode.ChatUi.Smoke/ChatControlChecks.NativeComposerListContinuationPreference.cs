using System.Reflection;
using Avalonia;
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
    internal static void NativeComposerListContinuationPreference()
    {
        // Frozen 09b302bedefd5f62: native literal Markdown, not a rich list node.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "composer-list-continuation-fixture";
        const string key = "client.composer.continueMarkdownLists";
        const string list = "1. item";
        const string bullet = "- foo";
        const string plain = "ordinary body";
        var root = Directory.CreateTempSubdirectory("lc-composer-list-continuation-");
        try
        {
            var database = Path.Combine(root.FullName, "fixture.db");
            string listThread;
            string plainThread;
            string bulletThread;
            using (var setup = new SqliteOrchestrationEngine(database))
            {
                setup.WriteSetting("providers.enableUpdateChecks", "false");
                setup.WriteSetting("providers.configured", "[]");
                setup.WriteSetting("client.composer.sendShortcut", "enter");
                setup.WriteSetting("project.location:" + project, root.FullName);
                listThread = setup.CreateThread(project, "Fixture", "Ordered draft", Selection).ThreadId;
                plainThread = setup.CreateThread(project, "Fixture", "Ordinary draft", Selection).ThreadId;
                bulletThread = setup.CreateThread(project, "Fixture", "Bullet draft", Selection).ThreadId;
                setup.WriteComposerDraft(bulletThread, bullet);
                setup.WriteComposerDraft(listThread, list);
                setup.WriteComposerDraft(plainThread, plain);
                Require(setup.ReadSetting(key) is null, "a new fixture has no persisted preference");
            }

            Run(enabled: true, persisted: null, changeTo: false);
            ResetList();
            Run(enabled: false, persisted: "false", changeTo: true);
            ResetList();
            Run(enabled: true, persisted: "true", changeTo: null);
            Console.WriteLine("Native composer list continuation accepted: default, persisted off/on, caret and ordinary newline.");

            void ResetList()
            {
                using var store = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                store.WriteComposerDraft(bulletThread, bullet);
                store.WriteComposerDraft(listThread, list);
                store.WriteComposerDraft(plainThread, plain);
            }

            void Run(bool enabled, string? persisted, bool? changeTo)
            {
                using var store = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                Require(observer.ReadSetting(key) == persisted, "the real settings store reads the expected preference before the new composer mounts");
                var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(listThread) };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var window = new MainWindow { Width = 1200, Height = 850, DataContext = vm };
                SettingsWindow? settings = null;
                try
                {
                    window.Show();
                    window.Activate();
                    var composer = window.FindControl<Composer>("ChatComposer")!;
                    var input = composer.FindControl<TextBox>("MessageInput")!;
                    WaitFor(() => window.IsActive && input.IsEffectivelyVisible && input.IsEffectivelyEnabled &&
                        input.Text == list && vm.ActiveThread?.ThreadId == listThread,
                        "fresh native composer mounts the exact owned stored ordered draft");
                    var newline = input.NewLine;
                    Require(!string.IsNullOrEmpty(newline), "the native editor exposes its actual newline sequence");
                    FocusEnd(list);
                    ShiftEnter();
                    WaitFor(() => input.Text?.StartsWith(list + newline, StringComparison.Ordinal) == true &&
                        vm.ComposerText.StartsWith(list + newline, StringComparison.Ordinal),
                        "real Shift+Enter creates a native unsent line in the literal ordered draft");
                    typeof(MainWindowViewModel).GetMethod("FlushComposerTextDraft",
                        BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
                    if (persisted is null)
                    {
                        Require((Exact(list + newline) || Exact(list + newline + "2. ")) &&
                            observer.ReadComposerDraft(listThread) == input.Text &&
                            observer.ReadComposerQueue().Count == 0 && observer.GetThread(listThread)!.Turns.Count == 0,
                            "mounted default-shift preflight reached one exact SQLite edit and no dispatch");
                        Console.WriteLine("Native list continuation preflight: default fresh composer, actual ordered draft and physical Shift+Enter newline.");
                        Require(Exact(list + newline + "2. "),
                            "W1185 red: default physical Shift+Enter continues the ordered Markdown list without submitting");
                    }
                    var listed = list + newline + (enabled ? "2. " : "");
                    WaitFor(() => Exact(listed) && observer.ReadComposerDraft(listThread) == listed,
                        "ordered body/caret and SQLite agree under the persisted preference");

                    var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                    Button? bulletRow = null;
                    WaitFor(() => (bulletRow = sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.DataContext is ThreadRow item && item.Thread.ThreadId == bulletThread))
                        is { Bounds.Height: > 0 }, "the owned ordinary bullet draft has a real sidebar row");
                    Click(window, bulletRow!);
                    WaitFor(() => vm.ActiveThread?.ThreadId == bulletThread && input.Text == bullet,
                        "the real sidebar click mounts the exact stored bullet");
                    FocusEnd(bullet);
                    ShiftEnter();
                    WaitFor(() => input.Text?.StartsWith(bullet + newline, StringComparison.Ordinal) == true,
                        "physical Shift+Enter adds a line without sending the bullet draft");
                    typeof(MainWindowViewModel).GetMethod("FlushComposerTextDraft",
                        BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
                    var expectedBullet = bullet + newline + (enabled ? "- " : "");
                    Require(Exact(expectedBullet) && observer.ReadComposerDraft(bulletThread) == expectedBullet &&
                        observer.GetThread(bulletThread)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0,
                        "native composer Shift+Enter bullet red: the enabled preference continues an ordinary bullet without sending");

                    Button? row = null;
                    WaitFor(() => (row = sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.DataContext is ThreadRow item && item.Thread.ThreadId == plainThread))
                        is { Bounds.Height: > 0 }, "the independently owned ordinary conversation has a real sidebar button");
                    Click(window, row!);
                    WaitFor(() => vm.ActiveThread?.ThreadId == plainThread && input.Text == plain,
                        "the physical click mounts the independently persisted ordinary plaintext draft");
                    FocusEnd(plain);
                    ShiftEnter();
                    WaitFor(() => Exact(plain + newline), "real plain Shift+Enter updated text and caret");
                    typeof(MainWindowViewModel).GetMethod("FlushComposerTextDraft",
                        BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
                    WaitFor(() => Exact(plain + newline) && observer.ReadComposerDraft(plainThread) == plain + newline,
                        "ordinary plaintext always receives only one native newline, no generated marker");
                    Require(!vm.IsActiveThreadRunning && !vm.HasQueuedPrompts && observer.ReadComposerQueue().Count == 0 &&
                        observer.GetThread(listThread)!.Turns.Count == 0 && observer.GetThread(plainThread)!.Turns.Count == 0,
                        "both actual keypad gestures are editor-only, with no provider admissions or queue");

                    if (changeTo is null) return;
                    vm.Settings.OpenPage("Chat");
                    var settingsButton = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.ToggleSettingsCommand));
                    Click(window, settingsButton);
                    WaitFor(() => vm.IsSettingsOpen && (settings = window.OwnedWindows.OfType<SettingsWindow>()
                        .SingleOrDefault(candidate => candidate.IsVisible)) is not null,
                        "physical Settings action opens the real owned preferences window");
                    ToggleSwitch? toggle = null;
                    WaitFor(() => (toggle = settings!.GetVisualDescendants().OfType<ToggleSwitch>().SingleOrDefault(control =>
                        control.IsEffectivelyVisible && control.DataContext is SettingRowViewModel
                        { Name: "自动续写 Markdown 列表" or "Continue Markdown lists automatically" })) is not null,
                        "actual Chat settings exposes the persisted continuation switch");
                    toggle!.BringIntoView();
                    Pump(140);
                    Require(toggle.IsEffectivelyEnabled && toggle.IsChecked == enabled &&
                        settings!.InputHitTest(Center(toggle, settings)) is Visual hit &&
                        (ReferenceEquals(toggle, hit) || toggle.IsVisualAncestorOf(hit)),
                        "the actual mounted setting starts at the current value and owns the physical hit point");
                    Click(settings!, toggle);
                    WaitFor(() => toggle.IsChecked == changeTo &&
                        observer.ReadSetting(key) == (changeTo.Value ? "true" : "false"),
                        "only the explicit native toggle writes the checked preference to SQLite");

                    void FocusEnd(string text)
                    {
                        Require(input.IsFocused || input.Focus(), "the real composer editor owns shortcuts");
                        window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
                        window.KeyRelease(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
                        WaitFor(() => Exact(text), "native End puts the collapsed caret at the exact current text end");
                    }

                    void ShiftEnter()
                    {
                        window.KeyPress(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
                        window.KeyRelease(Key.Enter, RawInputModifiers.Shift, PhysicalKey.Enter, null);
                        Pump(140);
                    }

                    bool Exact(string text) => input.IsFocused && input.Text == text && vm.ComposerText == text &&
                        input.CaretIndex == text.Length && input.SelectionStart == text.Length && input.SelectionEnd == text.Length;
                }
                finally
                {
                    settings?.Close();
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
                }
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
