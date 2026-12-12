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
    internal static void NativePanelHistory()
    {
        // Frozen reopenClosedView.test.ts:142. The ordinary entries are Files then Diff, newest first.
        foreach (var alreadyOpen in new[] { true, false })
        {
            var fixture = Directory.CreateTempSubdirectory("closed-panel-history-");
            try
            {
                var db = Path.Combine(fixture.FullName, "panel.db");
                const string key = "desktop.closed-inspector-tab";
                const string draft = "do not change my draft";
                string owner, peer;
                using (var first = new SqliteOrchestrationEngine(db))
                {
                    first.WriteSetting("project.location:panels", fixture.FullName);
                    owner = first.CreateThread("panels", "Fixture", "Panel owner", Selection).ThreadId;
                    peer = first.CreateThread("panels", "Fixture", "Peer", Selection).ThreadId;
                    first.WriteComposerDraft(owner, draft);
                    first.WriteSetting(key, peer + "\tFiles"); // Existing single-entry format.
                    var vm = Create(first, owner);
                    try
                    {
                        Require(!vm.CanReopenClosedInspectorTab, "a legacy entry cannot be borrowed by another conversation");
                        vm.SelectInspectorTabCommand.Execute("Files");
                        vm.SelectInspectorTabCommand.Execute("Diff");
                        foreach (var panel in new[] { "Files", "Diff" })
                            vm.CloseInspectorTabCommand.Execute(vm.InspectorTabs.Single(tab => tab.Id == panel));
                        Require(vm.InspectorTabs.Count == 0 && vm.CanReopenClosedInspectorTab,
                            "two ordinary panels were closed through their real commands");
                    }
                    finally { Close(vm); }
                }

                using var second = new SqliteOrchestrationEngine(db);
                var workspace = Create(second, owner);
                var window = new MainWindow { Width = 1440, Height = 810, DataContext = workspace };
                try
                {
                    workspace.IsRightPanelOpen = true;
                    window.Show();
                    Pump(320);
                    if (alreadyOpen) workspace.SelectInspectorTabCommand.Execute("Diff");
                    else
                    {
                        var launcher = window.FindControl<RightPanelTabs>("Inspector")!
                            .FindControl<Button>("ReopenClosedInspectorTabButton")!;
                        Require(launcher.IsEffectivelyVisible, "the empty inspector offers a reopen action after restart");
                        Click(window, launcher);
                    }
                    Pump(190);
                    Require(workspace.IsDiffTab && workspace.InspectorTabs.Single().Id == "Diff",
                        "the most recently closed tab is the selected Changes surface");
                    var add = window.FindControl<Button>("AddPanelButton")!;
                    Click(window, add, 230);
                    var flyout = (Flyout)add.Flyout!;
                    var reopen = ((StackPanel)flyout.Content!).Children.OfType<Button>()
                        .Single(button => button.Tag is "ReopenClosed");
                    Require(flyout.IsOpen && reopen.IsEffectivelyVisible && reopen.IsEffectivelyEnabled,
                        "the native Add menu still offers Files when the newest Changes tab is already open");
                    Require(reopen.Focus(), "the real reopen menu entry can receive the keyboard");
                    var popup = TopLevel.GetTopLevel(reopen)!;
                    popup.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                    popup.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                    Pump(240);
                    Require(!flyout.IsOpen && workspace.IsFilesTab && workspace.IsFileTreeVisible &&
                        workspace.InspectorTabs.Select(tab => tab.Id).SequenceEqual(["Diff", "Files"]) &&
                        !workspace.CanReopenClosedInspectorTab && workspace.ActiveInspectorFile is null &&
                        workspace.OpenFiles.Count == 0 && workspace.ComposerText == draft,
                        "restore skips an open duplicate, selects the older Files tab only, and leaves the draft untouched");
                    using var witness = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                    Require(witness.ReadSetting(key) == peer + "\tFiles" && witness.ReadComposerDraft(owner) == draft &&
                        witness.ListThreads().All(thread => thread.Turns.Count == 0),
                        "consumption drops only that owner's eligible entries and preserves the peer's legacy record");
                }
                finally { window.Close(); Close(workspace); }
            }
            finally { fixture.Delete(recursive: true); }
        }
        Console.WriteLine("Native closed panels: newest first, open duplicate skipped, peer history and draft preserved.");

        static MainWindowViewModel Create(SqliteOrchestrationEngine store, string id)
        {
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(id) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(vm.Settings, null);
            return vm;
        }
        static void Close(MainWindowViewModel vm) =>
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(vm, null);
    }
}
