using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Controls.Primitives;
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
    internal static void NativeThreadDetailsRecordedSnapshot()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "thread-details-typed-evidence";
        const string preference = "threadDetails.recordedDiagnostics.v1";
        const string sharedDefault = """{"default":true,"usage":"default","context":"default"}""";
        const string session = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
        const string foreignSession = "70cd36ea-804c-4d12-aaa1-cee2312067e9";
        const string contextDraft = "Keep the context thread's own draft";
        const string usageDraft = "Keep the failed thread's own draft";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.FullName;
        var path = Path.Combine(root, "fixture.sqlite");
        var previousPath = Environment.GetEnvironmentVariable("PATH");
        var previousGhRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var previousGhHost = Environment.GetEnvironmentVariable("GH_HOST");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.Root.CreateSubdirectory("empty-bin").FullName);
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GH_HOST", null);
            using var store = new SqliteOrchestrationEngine(path);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting(preference, sharedDefault);
            store.WriteSetting("project.location:" + project, root);
            var selection = new ModelSelection("offline-details-claude", ProviderDriverKind.Claude, "inert-details", "");
            var contextOwner = store.CreateThread(project, "Fixture", "Measured context owner", selection);
            var usageOwner = store.CreateThread(project, "Fixture", "Recorded usage owner", selection);
            var without = store.CreateThread(project, "Fixture", "Unmeasured ordinary owner", selection);
            var combined = store.CreateThread(project, "Fixture", "Both independent recorded categories", selection);
            var now = DateTimeOffset.UtcNow;
            var reset = now.AddMinutes(41);
            var combinedReset = now.AddMinutes(97);
            using var wire = JsonDocument.Parse("""
                {"type":"assistant","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8",
                 "message":{"usage":{"input_tokens":999999,"iterations":[
                    {"type":"message","input_tokens":100,"cache_read_input_tokens":1000,"output_tokens":50},
                    {"type":"advisor","input_tokens":800000}]}}}
                """);
            var parser = typeof(ClaudeCliDriver).Assembly.GetType("LiberCode.Providers.ClaudeTokenAccounting")!
                .GetMethod("Context", BindingFlags.NonPublic | BindingFlags.Static)!;
            var snapshot = (ClaudeContextSnapshot)parser.Invoke(null, [wire.RootElement, session, now])!;
            var measured = new TurnExecutionInfo(selection, null, null, Status: ThreadStatus.Completed,
                SessionScope: "local", SessionId: session, NativeSessionConfirmed: true,
                ClaudeUsage: new(ClaudeUsageStatus.Complete, true, InputTokens: 500000, OutputTokens: 1000))
                { ClaudeContext = snapshot };
            var contextTurn = store.AppendTurn(contextOwner.ThreadId, "Context prompt", "Context reply", selection, execution: measured);
            var usageTurn = store.AppendTurn(usageOwner.ThreadId, "Failed request", "Original usage-refusal evidence", selection,
                execution: new(selection, null, null, Status: ThreadStatus.Failed, LocalSettlementStartedAt: now,
                    UsageLimit: new(reset, "Pacific/Honolulu")));
            var ordinaryTurn = store.AppendTurn(without.ThreadId, "Unaffiliated source",
                "Usage limit reached. Context window 999k tokens. Literal untrusted transcript only.", selection,
                execution: measured with { SessionId = foreignSession });
            var historicMeasured = store.AppendTurn(combined.ThreadId, "Earlier exact context request",
                "Earlier exact completed response", selection, execution: measured);
            var historicFailed = store.AppendTurn(combined.ThreadId, "Later request hit usage limit",
                "Later provider diagnostic prose remains separate", selection,
                execution: new(selection, null, null, Status: ThreadStatus.Failed, LocalSettlementStartedAt: now,
                    UsageLimit: new(combinedReset, "Pacific/Honolulu")));
            var latestNeutral = store.AppendTurn(combined.ThreadId, "Newest ordinary request without metadata",
                "Newest ordinary reply, no records", selection, execution: new(selection, null, null));
            store.WriteComposerDraft(contextOwner.ThreadId, contextDraft);
            store.WriteComposerDraft(usageOwner.ThreadId, usageDraft);

            var vm = new MainWindowViewModel(store)
            {
                ActiveThread = store.GetThread(contextOwner.ThreadId),
                IsRightPanelOpen = false,
                IsTerminalOpen = false,
            };
            if (!vm.Projects.Any(item => item.Id == project))
                vm.Projects.Add(new ProjectOption(project, "Recorded diagnostics fixture", "Local", root));
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 950, Height = 640, DataContext = vm };
            var toolbar = window.FindControl<Button>("ClosedPanelDetailsButton")!;
            var popup = window.FindControl<Popup>("DetailsPopup")!;
            try
            {
                window.Show(); window.Activate();
                var details = OpenCurrent(contextOwner.ThreadId);
                Require(ContextWindowTokens.Measured(reader.GetThread(contextOwner.ThreadId)!.Turns.Single().Execution) == 1150 &&
                    ContextWindowTokens.Measured(reader.GetThread(without.ThreadId)!.Turns.Single().Execution) is null &&
                    reader.GetThread(usageOwner.ThreadId)!.Turns.Single().Execution?.UsageLimit?.ResetAt == reset &&
                    SettingsAre("default", "default") && Unchanged(),
                    "real SQLite resolves exactly one local final assistant measurement and one distinct typed failed usage record");
                Console.WriteLine("Native Thread Details snapshot preflight: physical details opened on owned saved context; exact typed usage and context records reread.");
                Require(details.FindControl<Control>("ThreadDetailsUsageSnapshot") is not null &&
                    details.FindControl<Control>("ThreadDetailsContextSnapshot") is not null,
                    "W1207 red: actual native Thread Details must expose optional recorded usage and context rows");
                var measuredLabel = ContextWindowTokens.Format(1150, CultureInfo.CurrentCulture);
                WaitFor(() => Visible(details, "ThreadDetailsContextSnapshot") &&
                    !Visible(details, "ThreadDetailsUsageSnapshot") &&
                    Label(details, "ThreadDetailsContextSnapshot").Contains(measuredLabel, StringComparison.Ordinal),
                    "only the exact measured 1,150-token context label is visible for the completed local Claude turn");
                SetVisibility(details, "ThreadDetailsHideContext");
                WaitFor(() => !Visible(details, "ThreadDetailsContextSnapshot") && SettingsAre("default", "hide"),
                    "physical Context Hide overrides the true shared default and persists only the context override");
                SetVisibility(details, "ThreadDetailsShowContext");
                WaitFor(() => Visible(details, "ThreadDetailsContextSnapshot") && SettingsAre("default", "show"),
                    "physical Context Show restores only the measured row and explicitly persists its override");
                SetVisibility(details, "ThreadDetailsUseSharedContext");
                WaitFor(() => Visible(details, "ThreadDetailsContextSnapshot") && SettingsAre("default", "default"),
                    "physical Context Use shared restores the exact default mode without losing measured content");
                var contextText = Label(details, "ThreadDetailsContextSnapshot");
                Require(!contextText.Contains("500k", StringComparison.OrdinalIgnoreCase) &&
                    !contextText.Contains("500000", StringComparison.Ordinal) && !contextText.Contains("999k", StringComparison.OrdinalIgnoreCase),
                    "billed tokens and unaffiliated transcript words do not masquerade as measured context");

                ClosePopup();
                vm.ActiveThread = store.GetThread(usageOwner.ThreadId);
                details = OpenCurrent(usageOwner.ThreadId);
                WaitFor(() => Visible(details, "ThreadDetailsUsageSnapshot") &&
                    !Visible(details, "ThreadDetailsContextSnapshot") &&
                    Label(details, "ThreadDetailsUsageSnapshot").Length > 0,
                    "the failed thread exposes its own structured usage-limit snapshot with no stale measured context");
                var usageText = Label(details, "ThreadDetailsUsageSnapshot");
                var localClock = TimeZoneInfo.ConvertTime(reset, TimeZoneInfo.Local).ToString("g", CultureInfo.CurrentCulture);
                Require(usageText.Contains(localClock, StringComparison.Ordinal) &&
                    !usageText.Contains("Original usage-refusal evidence", StringComparison.Ordinal) &&
                    !usageText.Contains("Pacific/Honolulu", StringComparison.Ordinal),
                    "the rendered usage snapshot includes the exact local reset clock, not copied provider text or source time zone");
                SetVisibility(details, "ThreadDetailsHideUsage");
                WaitFor(() => !Visible(details, "ThreadDetailsUsageSnapshot") && SettingsAre("hide", "default"),
                    "physical Usage Hide overrides true shared default while retaining the independent context mode");
                SetVisibility(details, "ThreadDetailsShowUsage");
                WaitFor(() => Visible(details, "ThreadDetailsUsageSnapshot") && SettingsAre("show", "default"),
                    "physical Usage Show restores the exact current failed execution diagnostic");
                SetVisibility(details, "ThreadDetailsUseSharedUsage");
                WaitFor(() => Visible(details, "ThreadDetailsUsageSnapshot") && SettingsAre("default", "default"),
                    "physical Usage Use shared restores the configured default without losing the local reset");

                ClosePopup();
                vm.ActiveThread = store.GetThread(without.ThreadId);
                details = OpenCurrent(without.ThreadId);
                Require(!Visible(details, "ThreadDetailsUsageSnapshot") && !Visible(details, "ThreadDetailsContextSnapshot") && Unchanged(),
                    "ordinary transcript lookalikes and a foreign native session never populate either optional row");
                ClosePopup();
                vm.ActiveThread = store.GetThread(combined.ThreadId);
                details = OpenCurrent(combined.ThreadId);
                var combinedClock = TimeZoneInfo.ConvertTime(combinedReset, TimeZoneInfo.Local)
                    .ToString("g", CultureInfo.CurrentCulture);
                bool ExactContext() => Visible(details, "ThreadDetailsContextSnapshot") &&
                    Label(details, "ThreadDetailsContextSnapshot").Contains(measuredLabel, StringComparison.Ordinal);
                bool ExactUsage() => Visible(details, "ThreadDetailsUsageSnapshot") &&
                    Label(details, "ThreadDetailsUsageSnapshot").Contains(combinedClock, StringComparison.Ordinal) &&
                    !Label(details, "ThreadDetailsUsageSnapshot").Contains(localClock, StringComparison.Ordinal);
                WaitFor(() => ExactContext() && ExactUsage() && SettingsAre("default", "default"),
                    "W1207 combined: separate recorded rows survive a newer same-owner neutral turn; both show their own typed evidence");
                var layoutButton = details.FindControl<Button>("ThreadDetailsReorder");
                Require(layoutButton is { IsEffectivelyVisible: true, Bounds.Width: > 0 },
                    "native Thread Details section reorder red: the actual Details card offers section ordering");
                var layout = details.FindControl<StackPanel>("ThreadDetailsBlockHost")!;
                var sections = new[] { "Workspace", "Diagnostics", "Git", "Relationships" }
                    .Select(name => details.FindControl<StackPanel>("ThreadDetails" + name + "Section")!).ToArray();
                var workspaceSection = sections[0];
                var diagnosticsSection = sections[1];
                var visibility = reader.ReadSetting(preference);
                const string layoutKey = "threadDetails.sectionOrder.v1";
                Require(reader.ReadSetting(layoutKey) is null && workspaceSection.IsEffectivelyVisible &&
                    diagnosticsSection.IsEffectivelyVisible && Y(workspaceSection) < Y(diagnosticsSection) && Ordered(sections),
                    "both existing native sections are real and default ordering does not write storage");
                MoveSection("ThreadDetailsMoveDiagnosticsUp");
                WaitFor(() => Y(diagnosticsSection) < Y(workspaceSection) &&
                    Ordered([sections[1], sections[0], sections[2], sections[3]]) &&
                    LayoutMatches(reader, "diagnostics", "workspace", "git", "relationships"),
                    "physical move reorders the same controls in the visual tree and commits only the ordered section IDs");
                Require(reader.ReadSetting(preference) == visibility && ExactContext() && ExactUsage() && Unchanged(),
                    "reordering preserves visibility, assistant evidence and the owned draft");
                ClosePopup();
                details = OpenCurrent(combined.ThreadId);
                using (var freshLayout = SqliteOrchestrationEngine.OpenCurrentSchema(path))
                    Require(LayoutMatches(freshLayout, "diagnostics", "workspace", "git", "relationships") &&
                        Ordered([sections[1], sections[0], sections[2], sections[3]]) && Y(diagnosticsSection) < Y(workspaceSection),
                        "reopening actual Details and a fresh database handle retains the visual order without recreating its controls");
                MoveSection("ThreadDetailsMoveDiagnosticsDown");
                WaitFor(() => Ordered(sections) && Y(workspaceSection) < Y(diagnosticsSection) &&
                    LayoutMatches(reader), "moving back saves the canonical empty default order");
                MoveSection("ThreadDetailsMoveDiagnosticsUp");
                MoveSection("ThreadDetailsResetSectionOrder");
                Require(Ordered(sections) && LayoutMatches(reader) && Unchanged(),
                    "explicit Restore defaults reuses the same sections and leaves the thread untouched");

                var canonicalLayout = reader.ReadSetting(layoutKey)!;
                AssertLegacyLayout(
                    """{"revision":"11111111111111111111111111111111","order":["relationships","retired","workspace","git","relationships"]}""",
                    [sections[3], sections[0], sections[1], sections[2]]);
                AssertLegacyLayout(
                    """{"revision":"22222222222222222222222222222222","order":["relationships","git"]}""",
                    [sections[0], sections[1], sections[3], sections[2]]);
                ClosePopup();
                store.WriteSetting(layoutKey, canonicalLayout);
                details = OpenCurrent(combined.ThreadId);
                WaitFor(() => Ordered(sections), "restoring the original fixture setting recovers the canonical order");

                void AssertLegacyLayout(string raw, Control[] expected)
                {
                    ClosePopup();
                    store.WriteSetting(layoutKey, raw);
                    details = OpenCurrent(combined.ThreadId);
                    WaitFor(() => Ordered(expected) && Y(workspaceSection) < Y(diagnosticsSection),
                        "native Thread Details missing section neighbor red: opening the mounted card inserts missing sections beside their default predecessors");
                    Require(reader.ReadSetting(layoutKey) == raw && reader.ReadSetting(preference) == visibility &&
                        ExactContext() && ExactUsage() && Unchanged(),
                        "viewing reconciled legacy layout neither rewrites settings nor changes thread evidence, drafts, or queue");
                }

                bool LayoutMatches(SqliteOrchestrationEngine store, params string[] expected)
                {
                    if (store.ReadSetting(layoutKey) is not { } raw) return false;
                    using var doc = JsonDocument.Parse(raw);
                    return doc.RootElement.GetProperty("order").EnumerateArray().Select(row => row.GetString()).SequenceEqual(expected) &&
                        Guid.TryParseExact(doc.RootElement.GetProperty("revision").GetString(), "N", out _);
                }
                double Y(Control section) => section.TranslatePoint(default, details)?.Y ?? double.NaN;
                bool Ordered(Control[] expected) =>
                    layout.Children.SequenceEqual(expected, ReferenceEqualityComparer.Instance);
                void MoveSection(string buttonName)
                {
                    var trigger = details.FindControl<Button>("ThreadDetailsReorder")!;
                    ClickInActualHost(trigger);
                    var menu = (Flyout)trigger.Flyout!;
                    Button? action = null;
                    WaitFor(() => menu.IsOpen && menu.Content is Panel content &&
                        (action = content.GetVisualDescendants().OfType<Button>().SingleOrDefault(x => x.Name == buttonName)) is
                            { IsEffectivelyEnabled: true, IsEffectivelyVisible: true, Bounds.Width: > 0 },
                        "the actual layout menu exposes a physically enabled section action");
                    ClickInActualHost(action!);
                    if (menu.IsOpen) menu.Hide();
                    Pump(100);
                }
                SetVisibility(details, "ThreadDetailsHideContext");
                WaitFor(() => !Visible(details, "ThreadDetailsContextSnapshot") && ExactUsage() && SettingsAre("default", "hide"),
                    "physical Context Hide removes that category while the same owner's exact recorded Usage remains");
                SetVisibility(details, "ThreadDetailsUseSharedContext");
                WaitFor(() => ExactContext() && ExactUsage() && SettingsAre("default", "default"),
                    "physical Context Use shared restores both under true local default");
                SetVisibility(details, "ThreadDetailsHideUsage");
                WaitFor(() => !Visible(details, "ThreadDetailsUsageSnapshot") && ExactContext() && SettingsAre("hide", "default"),
                    "physical Usage Hide removes that category while the same owner's measured Context remains");
                SetVisibility(details, "ThreadDetailsUseSharedUsage");
                WaitFor(() => ExactContext() && ExactUsage() && SettingsAre("default", "default") && Unchanged(),
                    "physical Usage Use shared restores both without history, draft or queue changes");
                SetVisibility(details, "ThreadDetailsToggleShared");
                WaitFor(() => !Visible(details, "ThreadDetailsUsageSnapshot") &&
                    !Visible(details, "ThreadDetailsContextSnapshot") && SettingsAre("default", "default", false),
                    "shared false hides both categories when there is no explicit override");
                SetVisibility(details, "ThreadDetailsShowUsage");
                WaitFor(() => ExactUsage() && !Visible(details, "ThreadDetailsContextSnapshot") &&
                    SettingsAre("show", "default", false) && Unchanged(),
                    "explicit Usage Show wins over false shared while Context still follows false shared");
                SetVisibility(details, "ThreadDetailsToggleShared");
                SetVisibility(details, "ThreadDetailsHideContext");
                WaitFor(() => ExactUsage() && !Visible(details, "ThreadDetailsContextSnapshot") &&
                    SettingsAre("show", "hide") && Unchanged(),
                    "the actual flyout sets three independent nondefault preferences on the same owner");
                var providerPolicy = reader.ReadSetting("providers.enableUpdateChecks");
                var projectPath = reader.ReadSetting("project.location:" + project);
                SetVisibility(details, "ThreadDetailsResetRecordedDiagnostics",
                    "native thread details reset diagnostics red: the actual flyout offers one reset for three preferences");
                const string resetDefaults = """{"default":false,"usage":"default","context":"default"}""";
                WaitFor(() => !Visible(details, "ThreadDetailsUsageSnapshot") && !Visible(details, "ThreadDetailsContextSnapshot") &&
                    reader.ReadSetting(preference) == resetDefaults,
                    "a physical reset hides both local rows and writes the canonical defaults");
                using (var rereadReset = SqliteOrchestrationEngine.OpenCurrentSchema(path))
                    Require(rereadReset.ReadSetting(preference) == resetDefaults &&
                        rereadReset.ReadSetting("providers.enableUpdateChecks") == providerPolicy &&
                        rereadReset.ReadSetting("project.location:" + project) == projectPath && Unchanged(),
                        "a fresh database handle retains the reset without editing other settings, history, drafts or queue");
                ClosePopup();
                details = OpenCurrent(combined.ThreadId);
                Require(!Visible(details, "ThreadDetailsUsageSnapshot") && !Visible(details, "ThreadDetailsContextSnapshot"),
                    "reopening the actual details pane does not show either opted-out diagnostic");
                Console.WriteLine("Native Thread Details snapshot accepted: opted-in exact context and usage independently survive a newer neutral turn; physical category overrides do not cross.");
            }
            finally
            {
                popup.IsOpen = false;
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }

            bool SettingsAre(string usageMode, string contextMode, bool sharedDefault = true)
            {
                if (reader.ReadSetting(preference) is not { } raw) return false;
                using var json = JsonDocument.Parse(raw);
                var item = json.RootElement;
                return item.GetProperty("default").GetBoolean() == sharedDefault && item.GetProperty("usage").GetString() == usageMode &&
                    item.GetProperty("context").GetString() == contextMode;
            }

            void SetVisibility(ThreadDetails details, string name,
                string mountedDescription = "the exact named visibility option is physically mounted")
            {
                var trigger = details.FindControl<Button>("ThreadDetailsDiagnosticsSettings")!;
                var flyout = trigger.Flyout!;
                if (!flyout.IsOpen) ClickInActualHost(trigger);
                WaitFor(() => flyout.IsOpen, "the physically opened recorded-diagnostics settings flyout is visible");
                Control? action = null;
                WaitFor(() =>
                {
                    var flyoutRoot = flyout is Flyout content ? content.Content as Control : null;
                    var items = flyout is MenuFlyout menu ? menu.Items.OfType<Control>() : Enumerable.Empty<Control>();
                    action = (flyoutRoot?.GetVisualDescendants().Prepend(flyoutRoot) ?? Enumerable.Empty<Visual>())
                        .OfType<Control>().Concat(items).FirstOrDefault(item => item.Name == name);
                    return action is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds.Width: > 0 };
                }, mountedDescription);
                ClickInActualHost(action!);
                if (flyout.IsOpen) flyout.Hide();
                Pump(100);
            }

            static void ClickInActualHost(Control control)
            {
                var host = TopLevel.GetTopLevel(control)!;
                var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), host)!.Value;
                Require(host.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                    "the actual native diagnostics control owns physical pointer input");
                host.MouseMove(point);
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Pump(100);
            }

            ThreadDetails OpenCurrent(string id)
            {
                WaitFor(() => window.IsActive && !popup.IsOpen && toolbar.IsEffectivelyVisible &&
                    toolbar.Bounds.Width > 0 && vm.ActiveThread?.ThreadId == id &&
                    typeof(MainWindowViewModel).GetProperty("CurrentProject", hidden)!.GetValue(vm) is ProjectOption { IsRemote: false, IsArchived: false } current && current.Id == project,
                    "the narrow details button belongs to the exact mounted native local thread");
                Click(window, toolbar);
                WaitFor(() => popup.IsOpen && popup.Child is ThreadDetails { IsEffectivelyVisible: true },
                    "physical opening mounts the actual narrow Thread Details popup");
                return (ThreadDetails)popup.Child!;
            }

            void ClosePopup()
            {
                Click(window, toolbar);
                WaitFor(() => !popup.IsOpen, "actual Details toggling closes before the owned session changes");
            }

            static bool Visible(ThreadDetails details, string name) =>
                details.FindControl<Control>(name) is { IsEffectivelyVisible: true };
            static string Label(ThreadDetails details, string name)
            {
                var row = details.FindControl<Control>(name)!;
                return string.Join(" ", row.GetVisualDescendants().Prepend(row).OfType<TextBlock>()
                    .Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text)).Select(t => t.Text));
            }
            bool Unchanged() => reader.ReadComposerQueue().Count == 0 &&
                reader.ReadComposerDraft(contextOwner.ThreadId) == contextDraft &&
                reader.ReadComposerDraft(usageOwner.ThreadId) == usageDraft &&
                reader.ReadComposerDraft(without.ThreadId) is null or "" &&
                reader.ReadComposerDraft(combined.ThreadId) is null or "" &&
                reader.GetThread(contextOwner.ThreadId)?.Turns is [var context] && context.TurnId == contextTurn.TurnId &&
                reader.GetThread(usageOwner.ThreadId)?.Turns is [var usage] && usage.TurnId == usageTurn.TurnId &&
                reader.GetThread(without.ThreadId)?.Turns is [var plain] && plain.TurnId == ordinaryTurn.TurnId &&
                reader.GetThread(combined.ThreadId)?.Turns is [var before, var failure, var neutral] &&
                before.TurnId == historicMeasured.TurnId && ContextWindowTokens.Measured(before.Execution) == 1150 &&
                failure.TurnId == historicFailed.TurnId && failure.Execution?.UsageLimit?.ResetAt == combinedReset &&
                neutral.TurnId == latestNeutral.TurnId && neutral.Execution is { UsageLimit: null, ClaudeContext: null };
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", previousPath);
            Environment.SetEnvironmentVariable("GH_REPO", previousGhRepo);
            Environment.SetEnvironmentVariable("GH_HOST", previousGhHost);
        }
    }
}
