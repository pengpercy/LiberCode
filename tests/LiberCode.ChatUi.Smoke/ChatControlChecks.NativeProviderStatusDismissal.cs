using System.Reflection;
using Avalonia;
using Avalonia.Controls;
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
    internal static void NativeProviderStatusDismissal()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "provider-status-dismissal-fixture";
        const string failure = "Claude Agent CLI 已安装，但运行失败。";
        const string timeout = "Claude Agent CLI 已安装，但运行失败。运行命令时超时。";
        const string mainDraft = "Keep this main draft.";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.FullName;
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        var db = Path.Combine(root, "fixture.sqlite");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.Root.CreateSubdirectory("empty-bin").FullName);
            using var store = new SqliteOrchestrationEngine(db);
            using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root);
            var selected = new ModelSelection("offline-claude-banner-a", ProviderDriverKind.Claude, "offline-claude", "");
            var other = selected with { InstanceId = "offline-claude-banner-b" };
            var instance = Provider(selected);
            var sibling = Provider(other);
            var codexPick = new ModelSelection("offline-codex-model-requirement", ProviderDriverKind.Codex, "offline-codex-model", "");
            var codex = Provider(codexPick) with { IsAuthenticated = true, Models = [],
                ModelUpdateRequirements = [new(codexPick.ModelId, "opaque fixture model label", "0.155.0")] };
            var parent = store.CreateThread(project, "Fixture", "Local banner parent", selected);
            var codexThread = store.CreateThread(project, "Fixture", "Local Codex version witness", codexPick);
            store.WriteComposerDraft(codexThread.ThreadId, "Preserve Codex draft");
            var neighbor = store.CreateThread(project, "Fixture", "Local banner sibling", other);
            var child = store.CreateLocalSideChat(parent.ThreadId, parent.ProjectId, "Local banner child", selected,
                parent.RuntimeMode, parent.InteractionMode)!;
            var savedParentTurn = store.AppendTurn(parent.ThreadId, "Offline first parent input", "Offline parent response", selected);
            var savedNeighborTurn = store.AppendTurn(neighbor.ThreadId, "Offline first sibling input", "Offline sibling response", other);
            store.WriteComposerDraft(parent.ThreadId, mainDraft);
            var vm = new MainWindowViewModel(store);
            if (!vm.Projects.Any(item => item.Id == project))
                vm.Projects.Add(new ProjectOption(project, "Offline provider banner fixture", "Local", root));
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var replace = typeof(SettingsViewModel).GetMethod("ReplaceProvider", hidden)!;
            var registered = (IReadOnlyList<SettingsProvider>)typeof(SettingsViewModel).GetField("_allProviders", hidden)!.GetValue(vm.Settings)!;
            Accept(instance, failure);
            Accept(sibling, failure);
            vm.ActiveThread = vm.Threads.Single(thread => thread.ThreadId == parent.ThreadId);

            var window = new MainWindow { Width = 1360, Height = 810, DataContext = vm };
            try
            {
                window.Show(); window.Activate();
                OpenOwnedSide();
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                var main = composer.FindControl<TextBox>("MessageInput")!;
                var side = inspector.FindControl<TextBox>("SideReplyInput")!;
                WaitFor(() => window.IsActive && main.IsEffectivelyVisible && side.IsEffectivelyVisible &&
                    vm.ActiveThread?.ThreadId == parent.ThreadId && vm.SideThread?.ThreadId == child.ThreadId &&
                    vm.IsSideThreadTab && vm.CanWriteMainConversation && main.Text == mainDraft &&
                    vm.ActiveThread?.Selection == selected && vm.SideThread?.LocalSideChatParentId == parent.ThreadId &&
                    vm.SideThread?.Selection == selected &&
                    typeof(MainWindowViewModel).GetProperty("CurrentProject", hidden)!.GetValue(vm) is ProjectOption { IsRemote: false, IsArchived: false } owner &&
                    owner.Id == project && Accepted(instance, failure) && Accepted(sibling, failure) &&
                    UnchangedDraftsAndTurns(), "real owned main + side Claude editors are mounted on the accepted passive failure");
                Console.WriteLine("Native provider dismissal preflight: owned local main/side Claude with accepted same-health fixture status.");
                var mainBanner = composer.FindControl<Control>("MainProviderStatusBanner");
                var sideBanner = inspector.FindControl<Control>("SideProviderStatusBanner");
                var dismissMain = composer.FindControl<Button>("DismissMainProviderStatus");
                var dismissSide = inspector.FindControl<Button>("DismissSideProviderStatus");
                Require(mainBanner is not null && sideBanner is not null && dismissMain is not null && dismissSide is not null,
                    "W1206 red: real local main and owned side editors must expose the shared provider status banner actions");

                WaitFor(() => Visible(mainBanner!, dismissMain!) && Visible(sideBanner!, dismissSide!) &&
                    SameVisibleDiagnostic(mainBanner!, sideBanner!), "accepted Claude failure appears in both exact surfaces");
                var originalDiagnostic = Diagnostic(mainBanner!);
                PhysicalClick(dismissMain!);
                WaitFor(() => !mainBanner!.IsEffectivelyVisible && !sideBanner!.IsEffectivelyVisible && UnchangedDraftsAndTurns(),
                    "one physical main dismissal suppresses the exact same status in both owners without creating a turn");
                Accept(instance, failure);
                Pump(150);
                Require(!mainBanner!.IsEffectivelyVisible && !sideBanner!.IsEffectivelyVisible && Accepted(instance, failure),
                    "a separately accepted but identical passive status does not reappear");

                SelectRow(neighbor.ThreadId);
                WaitFor(() => vm.ActiveThread?.ThreadId == neighbor.ThreadId && Visible(mainBanner!, dismissMain!) &&
                    Diagnostic(mainBanner!) == originalDiagnostic, "the exact same health and text on a different provider instance is not hidden");
                SelectRow(parent.ThreadId);
                WaitFor(() => vm.ActiveThread?.ThreadId == parent.ThreadId && !mainBanner!.IsEffectivelyVisible,
                    "revisiting the original conversation does not replay its unchanged dismissed status");
                OpenOwnedSide();
                WaitFor(() => side.IsEffectivelyVisible && vm.SideThread?.ThreadId == child.ThreadId &&
                    !sideBanner!.IsEffectivelyVisible, "the reopened actual side gives no stale replay");

                const string opaque = "W1206-do-not-show-opaque-diagnostic";
                replace.Invoke(vm.Settings, [new SettingsProvider(instance, ProviderHealth.Unverified, Detail: timeout,
                    DetailValues: [opaque]), false]);
                Pump(100);
                Require(Accepted(instance, timeout) && !mainBanner!.IsEffectivelyVisible &&
                    !sideBanner!.IsEffectivelyVisible, "known text with opaque substitutions is not a public diagnostic");
                Accept(instance, timeout);
                WaitFor(() => Accepted(instance, timeout) && Visible(mainBanner!, dismissMain!) &&
                    Visible(sideBanner!, dismissSide!) && SameVisibleDiagnostic(mainBanner!, sideBanner!) &&
                    Diagnostic(mainBanner!) != originalDiagnostic,
                    "a changed canonical timeout under the same Unverified enum resurfaces in both exact surfaces");
                PhysicalClick(dismissSide!);
                WaitFor(() => !mainBanner!.IsEffectivelyVisible && !sideBanner!.IsEffectivelyVisible &&
                    Accepted(instance, timeout) && UnchangedDraftsAndTurns(),
                    "one physical side dismissal synchronizes to main and does not change status, drafts, or history");
                Accept(instance, opaque);
                Pump(100);
                Require(Accepted(instance, opaque) && !mainBanner!.IsEffectivelyVisible && !sideBanner!.IsEffectivelyVisible &&
                    !window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                        text.Text?.Contains(opaque, StringComparison.Ordinal) == true), "unknown provider detail never reaches chat UI");
                Console.WriteLine("Native provider dismissal accepted: shared physical dismiss, sibling isolation, same-health changed detail restored, no CLI or turn.");

                // Keep the exact saved model, but introduce a trusted local
                // detection result where the installed CLI is too old for it.
                var unsupported = instance with
                {
                    IsAuthenticated = true,
                    Models = [],
                    ModelUpdateRequirements = [new(selected.ModelId, opaque, "2.0.0")],
                };
                AcceptCompatibility(unsupported, "1.0.0");
                WaitFor(() => registered.Any(row => row.Instance.InstanceId == selected.InstanceId && row.Health == ProviderHealth.Ready &&
                    row.Version == "1.0.0" && row.Instance.IsAuthenticated &&
                    row.Instance.ModelUpdateRequirements?.SingleOrDefault()?.MinimumVersion == "2.0.0") &&
                    vm.ActiveThread?.Selection == selected && vm.SideThread?.Selection == selected &&
                    peer.GetThread(parent.ThreadId)?.Selection == selected && peer.GetThread(child.ThreadId)?.Selection == selected &&
                    UnchangedDraftsAndTurns(),
                    "the owned editors still select the exact persisted model after an accepted healthy local compatibility result");
                Pump(110);
                Require(Visible(mainBanner!, dismissMain!) && Visible(sideBanner!, dismissSide!) &&
                    SameVisibleDiagnostic(mainBanner!, sideBanner!) &&
                    Diagnostic(mainBanner!).Contains("2.0.0", StringComparison.Ordinal) &&
                    !Diagnostic(mainBanner!).Contains(opaque, StringComparison.Ordinal),
                    "native selected model compatibility old red: a healthy local provider's exact older version needs a passive model notice");
                PhysicalClick(dismissMain!);
                WaitFor(() => !mainBanner!.IsEffectivelyVisible && !sideBanner!.IsEffectivelyVisible,
                    "a physical dismiss hides the exact repeated version warning in both owned editors");
                AcceptCompatibility(unsupported, "1.0.0");
                Pump(100);
                Require(!mainBanner!.IsEffectivelyVisible && !sideBanner!.IsEffectivelyVisible,
                    "the same version and compatibility policy stay dismissed");
                AcceptCompatibility(unsupported, "1.0.1");
                WaitFor(() => Visible(mainBanner!, dismissMain!) && Visible(sideBanner!, dismissSide!) &&
                    Diagnostic(mainBanner!).Contains("1.0.1", StringComparison.Ordinal),
                    "a different observed installed version is a new local compatibility warning");
                var retiredNotice = vm.MainProviderStatusNotice!;
                PhysicalClick(dismissSide!);
                WaitFor(() => !mainBanner!.IsEffectivelyVisible && !sideBanner!.IsEffectivelyVisible,
                    "the real side dismissal suppresses that exact version");
                AcceptCompatibility(unsupported with { ModelUpdateRequirements = [] }, "1.0.1");
                Pump(100);
                Require(!mainBanner!.IsEffectivelyVisible && !sideBanner!.IsEffectivelyVisible,
                    "policy relaxation does not create any compatibility message");
                AcceptCompatibility(unsupported, "1.0.1");
                WaitFor(() => Visible(mainBanner!, dismissMain!) && Visible(sideBanner!, dismissSide!),
                    "restoring the actual old policy after relaxation does not replay the retired dismissal");
                vm.DismissComposerProviderStatusCommand.Execute(retiredNotice);
                Pump(100);
                Require(Visible(mainBanner!, dismissMain!) && Visible(sideBanner!, dismissSide!),
                    "a delayed command from the vanished observation cannot dismiss the renewed same-version notice");
                AcceptCompatibility(unsupported, "2.0");
                WaitFor(() => !mainBanner!.IsEffectivelyVisible && !sideBanner!.IsEffectivelyVisible,
                    "an imprecise two-component installed version never manufactures a compatibility warning");

                AcceptCompatibility(unsupported with { Models = instance.Models }, "1.0.1");
                WaitFor(() => !mainBanner!.IsEffectivelyVisible && !sideBanner!.IsEffectivelyVisible && UnchangedDraftsAndTurns(),
                    "a present exact model overrides stale requirement metadata without sending or changing draft ownership");

                AcceptCompatibility(codex, "0.150.0");
                SelectRow(codexThread.ThreadId);
                WaitFor(() => registered.Any(row => row.Instance.InstanceId == codexPick.InstanceId &&
                    row.Health == ProviderHealth.Ready && row.Version == "0.150.0" &&
                    row.Instance.ModelUpdateRequirements?.SingleOrDefault()?.MinimumVersion == "0.155.0") &&
                    vm.ActiveThread?.ThreadId == codexThread.ThreadId && vm.ActiveThread?.Selection == codexPick &&
                    peer.GetThread(codexThread.ThreadId)?.Selection == codexPick && main.Text == "Preserve Codex draft",
                    "the real native main editor retains its exact persisted affected Codex model and owned input");
                Require(Visible(mainBanner!, dismissMain!) && Diagnostic(mainBanner!).Contains("Codex CLI", StringComparison.Ordinal) &&
                    Diagnostic(mainBanner!).Contains("0.150.0", StringComparison.Ordinal) &&
                    Diagnostic(mainBanner!).Contains("0.155.0", StringComparison.Ordinal) &&
                    !Diagnostic(mainBanner!).Contains("opaque fixture model label", StringComparison.Ordinal),
                    "native codex selected model compatibility old red: healthy local Codex needs a model-scoped passive version notice");
                PhysicalClick(dismissMain!);
                AcceptCompatibility(codex, "0.150.0");
                Pump(110);
                Require(!mainBanner!.IsEffectivelyVisible, "the identical Codex verdict stays dismissed");
                AcceptCompatibility(codex, "0.151.0");
                WaitFor(() => Visible(mainBanner!, dismissMain!) && Diagnostic(mainBanner!).Contains("0.151.0", StringComparison.Ordinal),
                    "a changed observed Codex version updates and reopens the notice");
                AcceptCompatibility(codex, "0.155.0");
                WaitFor(() => !mainBanner!.IsEffectivelyVisible && peer.GetThread(codexThread.ThreadId)?.Turns.Count == 0 &&
                    peer.ReadComposerDraft(codexThread.ThreadId) == "Preserve Codex draft" && peer.ReadComposerQueue().Count == 0,
                    "an installed version meeting the minimum suppresses stale model-gate metadata without sending");

                void AcceptCompatibility(ProviderInstanceInfo provider, string installedVersion) =>
                    replace.Invoke(vm.Settings, [new SettingsProvider(provider, ProviderHealth.Ready, Version: installedVersion), false]);

                void OpenOwnedSide() => vm.OpenRelatedThreadCommand.Execute(vm.Threads.Single(t => t.ThreadId == child.ThreadId));
                void SelectRow(string id)
                {
                    Button? row = null;
                    WaitFor(() => (row = window.GetVisualDescendants().OfType<Button>()
                        .FirstOrDefault(button => button.GetType().Name == "SessionRowButton" &&
                            button.DataContext is ThreadRow item && item.Thread.ThreadId == id &&
                            button.IsEffectivelyVisible && OwnsPointer(button))) is not null,
                        "the original exact sidebar row has a real pointer hit target");
                    PhysicalClick(row!);
                }

                bool OwnsPointer(Button button) => button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                    button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window) is { } point &&
                    window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit));
                void PhysicalClick(Button button)
                {
                    WaitFor(() => OwnsPointer(button), "the native dismiss or sidebar control owns actual pointer input");
                    Click(window, button);
                }

                static bool Visible(Control banner, Button close) => banner.IsEffectivelyVisible &&
                    close.IsEffectivelyVisible && close.IsEffectivelyEnabled && close.Bounds.Width > 0;
                static string Diagnostic(Control banner) => string.Join("|", banner.GetVisualDescendants().Prepend(banner)
                    .OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text)).Select(t => t.Text));
                static bool SameVisibleDiagnostic(Control first, Control second) =>
                    Diagnostic(first) is { Length: > 0 } text && Diagnostic(second) == text;
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            ProviderInstanceInfo Provider(ModelSelection selection) => new(selection.InstanceId, selection.Driver,
                "Offline Claude catalog", "", true, false,
                [new(selection.ModelId, "Offline Claude", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: Path.Combine(root, "not-a-provider")));
            void Accept(ProviderInstanceInfo provider, string safeDetail) =>
                replace.Invoke(vm.Settings, [new SettingsProvider(provider, ProviderHealth.Unverified, Detail: safeDetail), false]);
            bool Accepted(ProviderInstanceInfo provider, string safeDetail) => registered.Any(row =>
                row.Instance.InstanceId == provider.InstanceId && row.Health == ProviderHealth.Unverified && row.Detail == safeDetail);
            bool UnchangedDraftsAndTurns() => peer.ReadComposerDraft(parent.ThreadId) == mainDraft &&
                peer.ReadComposerDraft(neighbor.ThreadId) is null or "" && peer.ReadComposerQueue().Count == 0 &&
                peer.GetThread(parent.ThreadId)?.Turns is [var a] && a.TurnId == savedParentTurn.TurnId &&
                peer.GetThread(neighbor.ThreadId)?.Turns is [var b] && b.TurnId == savedNeighborTurn.TurnId &&
                peer.GetThread(child.ThreadId)?.Turns.Count == 0 && peer.ReadSetting("providers.configured") == "[]";
        }
        finally { Environment.SetEnvironmentVariable("PATH", originalPath); }
    }
}
