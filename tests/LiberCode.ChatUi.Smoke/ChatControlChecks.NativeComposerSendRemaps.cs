using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerSendRemaps()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "remap-fixture", text = "two\nlines", first = "Initial inert run";
        var root = Directory.CreateTempSubdirectory("lc-native-composer-remap-");
        try
        {
            var db = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var selection = new ModelSelection("fixture-remap", ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline fixture", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName));
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting($"project.location:{project}", root.FullName);
            store.WriteSetting("client.composer.sendShortcut", "enter");
            store.WriteSetting("client.composer.followUp", "steer");
            store.WriteSetting("keybindings:composer.sendAlternate", "alt+q");
            store.WriteSetting("keybindings:composer.sendBackground", "alt+b");
            var original = store.CreateThread(project, "Fixture", "Actual running owner", selection);
            Require(store.WriteProjectComposerDraft(project, text, previousRevision: null) is not null,
                "separate persisted multiline project draft exists");
            var draftId = observer.ReadProjectComposerDraftLocations()[project];
            var vm = new MainWindowViewModel(store) { ActiveThread = original };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var driver = new SidebarDraftPromotionFixture();
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;
            var window = new MainWindow { Width = 1250, Height = 830, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                WaitFor(() => input.IsEffectivelyVisible && vm.SelectedProvider?.InstanceId == selection.InstanceId,
                    "real native existing-thread composer and inert provider are active");
                Type(first);
                Click(window, send);
                WaitFor(() => driver.Requests.Count == 1 && vm.CanSendActiveFollowUp && !driver.Release.Task.IsCompleted,
                    "actual selected conversation has a busy native run held inside the inert driver");
                Type(text);
                Press(Key.B, PhysicalKey.B, RawInputModifiers.Alt);
                Require(driver.Requests.Count == 1 && observer.ListThreads().Count == 1 && observer.ReadComposerQueue().Count == 0,
                    "Alt+B while the busy existing composer owns input is not a background send");
                Type(text);
                Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control | RawInputModifiers.Shift);
                Require(driver.Requests.Count == 1 && observer.ReadComposerQueue().Count == 0,
                    "old Control+Shift+Enter while running does not dispatch");
                Type(text);
                Press(Key.Q, PhysicalKey.Q, RawInputModifiers.Alt);
                for (var i = 0; i < 175 && observer.ReadComposerQueue().Count == 0; i++) Pump(20);
                var queued = observer.ReadComposerQueue();
                Require(queued.Count == 1 && queued[0].ThreadId == original.ThreadId && queued[0].Text == text &&
                    driver.Requests.Count == 1 && vm.ActiveThread?.ThreadId == original.ThreadId,
                    "W1043 red: Alt+Q from the actual busy composer must enqueue exactly one alternate follow-up.");

                const string ordinary = "Normal foreground follow-up";
                Type(ordinary);
                Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
                WaitFor(() => vm.AttachmentFeedback is "当前不能引导，草稿已保留。可选择排队。" or
                    "Steering is unavailable. Your draft was kept; you can choose Queue.",
                    "Control+Enter takes normal steer preference, unavailable in the deliberately inert driver");
                Require(observer.ReadComposerQueue().Count == 1 && input.Text == ordinary && driver.Requests.Count == 1,
                    "legacy busy modifier is no longer alternate and preserves the refused foreground draft");

                driver.Release.TrySetResult();
                WaitFor(() => driver.Requests.Count == 2 &&
                    observer.GetThread(original.ThreadId)?.Turns.Count == 2 && observer.ReadComposerQueue().Count == 0 &&
                    !vm.CanSendActiveFollowUp,
                    "real original and queued alternate settle in the original durable conversation");
                WaitFor(() => DraftButton() is not null, "untouched project draft still has its actual sidebar entry");
                Click(window, DraftButton()!);
                WaitFor(() => vm.ActiveThread is null && vm.DraftProject?.Id == project && input.Text == text,
                    "same native editor now owns the separate persisted project draft");
                Require(input.Focus(), "actual project draft composer owns the keys");
                Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control | RawInputModifiers.Shift);
                Require(driver.Requests.Count == 2 && observer.ListThreads().Count == 1,
                    "old Control+Shift+Enter in a project draft doesn't create a background thread");
                Type(text);
                Press(Key.B, PhysicalKey.B, RawInputModifiers.Alt);
                WaitFor(() => driver.Requests.Count == 3 && observer.ListThreads().Count == 2,
                    "Alt+B in the actual eligible draft dispatches exactly one separate native turn");
                var promoted = observer.ListThreads().Single(thread => thread.ThreadId != original.ThreadId);
                WaitFor(() => observer.GetThread(promoted.ThreadId)?.Turns.SingleOrDefault() is { UserMessage: text } &&
                    observer.ReadProjectComposerDraft(project)?.Body != text,
                    "the exact multiline draft is stored in only the new conversation");
                Require(vm.ActiveThread?.ThreadId != promoted.ThreadId &&
                    driver.Requests[2].ConversationOwnerId == promoted.ThreadId &&
                    observer.GetThread(original.ThreadId)?.Turns.Count == 2 &&
                    observer.ReadComposerDraft(original.ThreadId) == ordinary,
                    "background leaves the original conversation and its refused edit unchanged");
                Console.WriteLine("Native composer send remaps: real busy alternate and background draft, legacy keys and owner fences.");

                Button? DraftButton() => sidebar.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    button.Name == "SidebarDraftRow" && button.IsEffectivelyVisible &&
                    button.DataContext is SidebarProjectDraftRow row && row.DraftId == draftId);
                void Type(string body)
                {
                    Require(input.Focus(), "actual composer text box accepts routed keys");
                    input.SelectAll();
                    window.KeyTextInput(body);
                    WaitFor(() => input.Text == body && vm.ComposerText == body, "native text was accepted by its actual owner");
                }
                void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers)
                {
                    window.KeyPress(key, modifiers, physical, null);
                    window.KeyRelease(key, modifiers, physical, null);
                    Pump(110);
                }
            }
            finally
            {
                driver.Release.TrySetResult();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
