using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen useComposerSelection.browser.test.tsx:139. No provider is started.
    internal static void NativeQueuedModelPick()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var dir = Directory.CreateTempSubdirectory("libercode-queued-model-pick-");
        try
        {
            var path = Path.Combine(dir.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            const string project = "queue-model-pick";
            const string body = "Check this later";
            var original = new ModelSelection("cursor", ProviderDriverKind.Cursor, "claude-opus-5-5", "medium");
            var target = new ModelSelection("cursor", ProviderDriverKind.Cursor, "auto-smart", "");
            var provider = new ProviderInstanceInfo("cursor", original.Driver, "Cursor", "Offline", true, true,
                [new(target.ModelId, "Auto", original.Driver, [], ""),
                 new(original.ModelId, "Opus", original.Driver, ["medium"], "medium")]);
            store.WriteSetting($"project.location:{project}", dir.FullName);
            var thread = store.CreateThread(project, "Fixture", "Queued model owner", original);
            var id = Guid.NewGuid();
            var other = Guid.NewGuid();
            Require(store.TryQueueComposerPrompt(new(id, thread.ThreadId, body, original, null, null, 1), false) &&
                store.TryQueueComposerPrompt(new(other, thread.ThreadId, "Leave this alone", original, null, null, 2), false),
                "two unclaimed receipts are ready before the native app opens");
            var workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace,
                new[] { provider });
            workspace.ActiveThread = null;
            workspace.ActiveThread = store.GetThread(thread.ThreadId);
            var window = new MainWindow { Width = 1250, Height = 890, DataContext = workspace };
            try
            {
                window.Show();
                Pump(230);
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var editor = composer.FindControl<TextBox>("QueuedEditInput")!;
                var main = composer.FindControl<TextBox>("MessageInput")!;
                var picker = composer.FindControl<ComboBox>("QueuedEditRoutePicker")!;
                Await(() => composer.GetVisualDescendants().OfType<Button>().Any(x => x.IsEffectivelyVisible &&
                    x.Name == "QueueEditButton" && x.DataContext is QueuedPrompt row && row.Id == id) &&
                    !composer.GetVisualDescendants().OfType<ToggleButton>().Any(x => x.Name == "QueueDisclosure" && x.IsEffectivelyVisible),
                    "short queues expose the exact edit action without a disclosure");
                var modifier = (OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control) |
                    RawInputModifiers.Shift;
                CheckStored(original, null);
                Edit();
                OpenPicker();
                var host = TopLevel.GetTopLevel((Control)picker.ContainerFromIndex(1)!)!;
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Await(() => !picker.IsDropDownOpen && workspace.IsEditingQueuedPrompt && workspace.QueuedEditSelection is null,
                    "Escape dismisses only the model list, not the in-progress queue edit");
                ChooseModel();
                CheckStored(original, null);
                EndEdit(save: false);
                CheckStored(original, null);

                const string draft = "My independent ordinary draft";
                main.Focus();
                window.KeyTextInput(draft);
                Await(() => store.ReadComposerDraft(thread.ThreadId) == draft, "the ordinary text draft is durable");
                Edit();
                Require(workspace.QueuedEditSelection is null, "cancel discards the unsaved model choice");
                ChooseModel();
                CheckStored(original, draft);
                EndEdit(save: true);
                CheckStored(target, draft);
                Require(workspace.QueuedPrompts[0].Selection == target && workspace.QueuedPrompts[1].Selection == original &&
                    workspace.QueuedPrompts.All(row => row.RequiresManualStart),
                    "only the chosen queued row changes, and both still require manual start");
                main.Focus();
                Toggle();
                Await(() => workspace.IsModelPickerOpen && !picker.IsDropDownOpen,
                    "the same shortcut returns to the ordinary picker outside the queue editor");
                CheckStored(target, draft);

                void Toggle()
                {
                    window.KeyPress(Key.M, modifier, PhysicalKey.M, "m");
                    window.KeyRelease(Key.M, modifier, PhysicalKey.M, "m");
                    Pump(120);
                }

                void Edit()
                {
                    var edit = composer.GetVisualDescendants().OfType<Button>().Single(x =>
                        x.IsEffectivelyVisible && x.DataContext is QueuedPrompt p && p.Id == id &&
                        AutomationProperties.GetName(x) == p.QueueEditButtonLabel);
                    Click(window, edit);
                    Await(() => editor.IsEffectivelyVisible && editor.IsFocused && editor.Text == body &&
                        picker.IsEffectivelyVisible, "the real edit button focuses the queued draft");
                }

                void OpenPicker()
                {
                    editor.Focus();
                    Toggle();
                    Require(picker.IsDropDownOpen && !workspace.IsModelPickerOpen,
                        "the model shortcut in a queued edit opens the queue picker, not the conversation picker: " +
                        $"queue={picker.IsDropDownOpen} main={workspace.IsModelPickerOpen}".ToLowerInvariant());
                    Await(() => picker.ContainerFromIndex(1) is ComboBoxItem { IsEffectivelyVisible: true, Bounds.Height: > 0 },
                        "the native dropdown has mounted the model rows");
                    Require(picker.Items[1] is ProjectModelOption option && option.Selection == target,
                        "the queued editor offers the precise Cursor Auto model");
                }

                void ChooseModel()
                {
                    OpenPicker();
                    var item = (ComboBoxItem)picker.ContainerFromIndex(1)!;
                    var popup = TopLevel.GetTopLevel(item)!;
                    var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), popup)!.Value;
                    popup.MouseMove(point);
                    popup.MouseDown(point, MouseButton.Left);
                    popup.MouseUp(point, MouseButton.Left);
                    Await(() => !picker.IsDropDownOpen && workspace.QueuedEditSelection == target &&
                        workspace.IsEditingQueuedPrompt && workspace.QueuedEditText == body,
                        "clicking Auto changes only the queued edit draft before explicit save");
                }

                void EndEdit(bool save)
                {
                    var button = composer.GetVisualDescendants().OfType<Button>().Single(x =>
                        x.IsEffectivelyVisible && (save ? x.Name == "QueuedEditSaveButton" :
                            ReferenceEquals(x.Command, workspace.CancelQueuedPromptEditCommand)));
                    Click(window, button);
                    Await(() => !workspace.IsEditingQueuedPrompt && !picker.IsEffectivelyVisible,
                        "the actual save or cancel button closes the queue editor");
                }

                void CheckStored(ModelSelection queued, string? draft)
                {
                    using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                    var rows = observer.ReadComposerQueue();
                    Require(rows.Count == 2 && rows[0].Id == id && rows[0].Selection == queued && rows[0].Text == body &&
                        rows[1].Id == other && rows[1].Selection == original && rows.All(row => !row.Claimed),
                        "a second SQLite reader sees only the intended FIFO receipt");
                    Require(observer.GetThread(thread.ThreadId) is { Turns.Count: 0 } saved && saved.Selection == original &&
                        observer.ReadPendingComposerModel(thread.ThreadId, original) is null &&
                        observer.ReadComposerDraft(thread.ThreadId) == draft && (main.Text ?? "") == (draft ?? "") &&
                        workspace.SelectedProvider?.InstanceId == original.InstanceId &&
                        workspace.SelectedModel?.Id == original.ModelId && workspace.SelectedEffort == original.Effort,
                        "the conversation model, ordinary draft and provider history are unchanged");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { dir.Delete(recursive: true); }

        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 150 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }
}
