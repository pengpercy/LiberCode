using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDraftBackgroundShortcut()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Requires the Linux inert fixture.");
        Run(background: false);
        Run(background: true);
        Console.WriteLine("Native draft shortcuts: foreground selects the promoted run; background sends without selecting it.");

        static void Run(bool background)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            const string project = "fixture-shortcut", text = "One line for the inert provider", kept = "Unrelated unsent body";
            var root = Directory.CreateTempSubdirectory("lc-native-draft-shortcut-");
            try
            {
                var path = Path.Combine(root.FullName, "fixture.sqlite");
                using var store = new SqliteOrchestrationEngine(path);
                using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                var selection = new ModelSelection("fixture-shortcut", ProviderDriverKind.Codex, "fixture-model", "");
                var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline fixture", "", true, true,
                    [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName));
                store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                    LiberCodeJsonContext.Default.ListProviderInstanceInfo));
                store.WriteSetting($"project.location:{project}", root.FullName);
                var unrelated = store.CreateThread(project, "Fixture", "Unrelated", selection);
                store.WriteComposerDraft(unrelated.ThreadId, kept);
                Require(store.WriteProjectComposerDraft(project, text, previousRevision: null) is not null, "seed the exact real project draft");
                var id = observer.ReadProjectComposerDraftLocations()[project];
                store.WriteSetting("client.composer.sendShortcut", "mod-enter");
                var vm = new MainWindowViewModel(store);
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
                    Pump(170);
                    var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                    var composer = window.FindControl<Composer>("ChatComposer")!;
                    var input = composer.FindControl<TextBox>("MessageInput")!;
                    var send = composer.FindControl<Button>("PrimarySendButton")!;
                    WaitFor(() => DraftButton() is not null, "actual native project draft row is mounted");
                    Click(window, DraftButton()!);
                    WaitFor(() => vm.ActiveThread is null && vm.DraftProject?.Id == project && input.Text == text &&
                        ComposerPreferences.Read(observer.ReadSetting).RequiresSendModifier(text) && send.IsEffectivelyEnabled &&
                        vm.SelectedProvider?.InstanceId == selection.InstanceId, "real project composer owns the draft and exact modifier setting");
                    Require(input.Focus() && input.IsFocused && driver.Requests.Count == 0, "the actual editor owns the key");
                    var key = background ? RawInputModifiers.Control | RawInputModifiers.Alt : RawInputModifiers.Control;
                    window.KeyPress(Key.Enter, key, PhysicalKey.Enter, null);
                    window.KeyRelease(Key.Enter, key, PhysicalKey.Enter, null);
                    for (var i = 0; i < 325 && driver.Requests.Count == 0; i++) Pump(20);
                    Require(driver.Requests.Count == 1, background
                        ? "W1036 red: Mod+Alt+Enter on the actual one-line project draft must dispatch exactly one background turn"
                        : "ordinary Mod+Enter must still dispatch the actual draft");
                    var request = driver.Requests.Single();
                    var promoted = observer.ListThreads().Single(thread => thread.ThreadId != unrelated.ThreadId);
                    Require(request.ConversationOwnerId == promoted.ThreadId && request.Prompt.Contains(text, StringComparison.Ordinal) &&
                        promoted.ProjectId == project && !driver.Release.Task.IsCompleted,
                        "the exact native draft is dispatched to its own durable conversation with the inert provider still held");
                    WaitFor(() => (background ? vm.ActiveThread?.ThreadId != promoted.ThreadId : vm.ActiveThread?.ThreadId == promoted.ThreadId) &&
                        observer.ReadProjectComposerDraft(project)?.Body != text,
                        "foreground selects its promoted run, while background leaves that run unselected; consumed body cannot be resent");
                    driver.Release.TrySetResult();
                    WaitFor(() => observer.GetThread(promoted.ThreadId)?.Turns.SingleOrDefault() is { UserMessage: text, Execution.Status: ThreadStatus.Completed },
                        "the exact separately released local turn settles durably");
                    Require(driver.Requests.Count == 1 && (!background || vm.ActiveThread?.ThreadId != promoted.ThreadId) &&
                        observer.ReadComposerQueue().Count == 0 && observer.GetThread(unrelated.ThreadId)?.Turns.Count == 0 &&
                        observer.ReadComposerDraft(unrelated.ThreadId) == kept,
                        "dispatch and completion never touch a peer draft or select a background run");

                    Button? DraftButton() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.Name == "SidebarDraftRow" && button.IsEffectivelyVisible &&
                        button.DataContext is SidebarProjectDraftRow row && row.DraftId == id);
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
}
