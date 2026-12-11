using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarProjectDraftPreview()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Requires the opt-in Linux shell-free fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "draft-preview-fixture", initial = "First draft preview", updated = "Updated draft preview";
        const string witnessDraft = "Unrelated saved conversation draft";
        const string quote = "Cache the parsed config per worktree.", question = "Why per worktree?";
        var encoded = $"[Assistant quote](t3-citation://v1/fixture/source/message?text={Uri.EscapeDataString(quote)}&start=0&end={quote.Length}&prefix=&suffix=) {question}";
        var root = Directory.CreateTempSubdirectory("libercode-native-draft-preview-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var selection = new ModelSelection("fixture-native-draft-preview", ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline fixture", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName));
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting($"project.location:{project}", root.FullName);
            var witness = store.CreateThread(project, "Fixture", "Unrelated saved conversation", selection);
            store.WriteComposerDraft(witness.ThreadId, witnessDraft);
            Require(store.WriteProjectComposerDraft(project, initial, previousRevision: null) is not null,
                "the initial unsent project body is in real SQLite before opening the native window");
            var draftId = observer.ReadProjectComposerDraftLocations()[project];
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
                Pump(170);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                Click(window, ThreadButton(witness.ThreadId));
                Await(() => vm.ActiveThread?.ThreadId == witness.ThreadId && input.Text == witnessDraft,
                    "the native unrelated sidebar row opens its own ordinary draft");
                Await(() => DraftButton() is not null, "the existing native sidebar has the original unsent project row");
                Click(window, DraftButton()!);
                Await(() => vm.ActiveThread is null && vm.DraftProject?.Id == project && input.Text == initial,
                    "the real stable project row opens the untouched draft without sending it");
                Require(HasPreview(initial), "the exact native unsent project row exposes the authored draft preview and unsent status");
                Type(updated);
                Await(() => HasPreview(updated), "editing the actual Composer updates the accessible and visible sidebar preview");
                Require(observer.ReadProjectComposerDraftLocations()[project] == draftId && driver.Requests.Count == 0,
                    "editing does not create a second project draft or dispatch a turn");
                Click(window, ThreadButton(witness.ThreadId));
                Await(() => vm.ActiveThread?.ThreadId == witness.ThreadId && input.Text == witnessDraft,
                    "the unrelated conversation remains selectable with its own draft");
                var stable = DraftButton();
                Type("Unrelated changed draft");
                Pump(650);
                Require(ReferenceEquals(DraftButton(), stable) && HasPreview(updated),
                    "typing in an unrelated conversation does not replace or contaminate the unsent project row");
                Click(window, DraftButton()!);
                Await(() => vm.ActiveThread is null && input.Text == updated, "the identical project draft survives leaving and returning");
                Type(encoded);
                Await(() => HasPreview(quote + " " + question), "the real row presents only the inert legacy quotation and surrounding draft text");
                Require(!AutomationProperties.GetName(DraftButton()!)!.Contains("t3-citation", StringComparison.Ordinal) &&
                    !DraftButton()!.GetVisualDescendants().OfType<Button>().Any(x => x.IsEffectivelyVisible),
                    "the preview does not expose an actionable link or raw citation URI");
                Click(window, ThreadButton(witness.ThreadId));
                Await(() => vm.ActiveThread?.ThreadId == witness.ThreadId && observer.ReadProjectComposerDraft(project)?.Body == encoded,
                    "the rendered quotation leaves the exact durable authored bytes unchanged");
                Click(window, DraftButton()!);
                Await(() => vm.ActiveThread is null && input.Text == encoded && HasPreview(quote + " " + question),
                    "opening the draft restores its original content, not the display-only preview");

                var send = composer.FindControl<Button>("PrimarySendButton")!;
                Await(() => send.IsEffectivelyVisible && send.IsEffectivelyEnabled && vm.SelectedProvider?.InstanceId == selection.InstanceId,
                    "only the owned in-memory provider is eligible for the real project Draft Send button");
                Click(window, send);
                Await(() => vm.ActiveThread is not null && vm.ActiveThread.ThreadId != witness.ThreadId && driver.Requests.Count == 1,
                    "the exact project draft promotes through ordinary native Send and only the inert provider sees it");
                var promoted = vm.ActiveThread!;
                Await(() => DraftButton() is null && observer.ReadProjectComposerDraft(project) is null,
                    "the exact unsent row disappears while its promoted run is still executing");
                Require(observer.GetThread(promoted.ThreadId)?.Turns.Count == 0 && !driver.Release.Task.IsCompleted,
                    "removal was observed before the fake provider was allowed to finish");
                driver.Release.TrySetResult();
                Await(() => observer.GetThread(promoted.ThreadId)?.Turns.SingleOrDefault()?.Execution?.Status == ThreadStatus.Completed,
                    "the separately released inert local turn settles");
                Require(ThreadButton(promoted.ThreadId).IsEffectivelyVisible &&
                    driver.Requests[0].ConversationOwnerId == promoted.ThreadId &&
                    driver.Requests[0].Prompt.Contains(question, StringComparison.Ordinal) &&
                    observer.GetThread(witness.ThreadId)!.Turns.Count == 0 &&
                    observer.ReadComposerDraft(witness.ThreadId) == "Unrelated changed draft",
                    "only the promoted conversation is sent, and the unrelated conversation's edit is retained");

                Button? DraftButton() => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(x =>
                    x.Name == "SidebarDraftRow" && x.IsEffectivelyVisible && x.DataContext is SidebarProjectDraftRow r && r.DraftId == draftId);
                Button ThreadButton(string owner) => sidebar.GetVisualDescendants().OfType<Button>().Single(x =>
                    x.IsEffectivelyVisible && x.Classes.Contains("threadRow") && x.DataContext is ThreadRow row && row.Thread.ThreadId == owner);
                bool HasPreview(string value) => DraftButton() is { } button &&
                    AutomationProperties.GetName(button) is { } name && name.StartsWith(value + ", ", StringComparison.Ordinal) &&
                    (name.EndsWith("Unsent draft", StringComparison.OrdinalIgnoreCase) || name.EndsWith("未发送草稿", StringComparison.Ordinal)) &&
                    button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == value);
                void Type(string text)
                {
                    input.Focus();
                    input.SelectAll();
                    window.KeyTextInput(text);
                    Await(() => input.Text == text && vm.ComposerText == text, "native text input authors the complete unmodified draft body");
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
        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 325 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }

    private sealed class SidebarDraftPromotionFixture : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Inert local draft-promotion fixture";
        public List<ProviderTurnRequest> Requests { get; } = [];
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This fixture must not start any real provider");
        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            await Release.Task.WaitAsync(cancellationToken);
            yield return new(ProviderStreamEventKind.Completed, "Offline fixture response");
        }
    }
}
