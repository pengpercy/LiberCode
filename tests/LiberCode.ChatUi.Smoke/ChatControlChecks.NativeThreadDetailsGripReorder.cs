using System.Reflection;
using System.Text.Json;
using Avalonia;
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
    // Frozen threadDetailsItems.test.ts:45 and ThreadDetailsBlocks.tsx grip route.
    internal static void NativeThreadDetailsGripReorder()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-details-grip-fixture";
        const string layoutKey = "threadDetails.sectionOrder.v1";
        const string preference = "threadDetails.recordedDiagnostics.v1";
        const string shared = """{"default":true,"usage":"default","context":"default"}""";
        const string draft = "Keep this exact local draft";
        const string siblingDraft = "Keep the other local draft";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("repo").FullName;
        var path = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        var previousPath = Environment.GetEnvironmentVariable("PATH");
        MainWindowViewModel? vm = null;
        MainWindow? window = null;
        try
        {
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "",
                "inert fixture disables application updates and Git transport before constructing workspace");
            Environment.SetEnvironmentVariable("PATH", fixture.Root.CreateSubdirectory("empty-bin").FullName);
            using var store = new SqliteOrchestrationEngine(path);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting(preference, shared);
            store.WriteSetting("project.location:" + project, root);
            var selection = new ModelSelection("offline-details-grip", ProviderDriverKind.Claude, "inert-details", "");
            var owner = store.CreateThread(project, "Fixture", "Exact local Details owner", selection);
            var sibling = store.CreateThread(project, "Fixture", "Separate saved thread", selection);
            var turn = store.AppendTurn(owner.ThreadId, "Saved question", "Saved response", selection);
            store.WriteComposerDraft(owner.ThreadId, draft);
            store.WriteComposerDraft(sibling.ThreadId, siblingDraft);
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.ActiveThread = store.GetThread(owner.ThreadId);
            vm.IsRightPanelOpen = false;
            vm.IsTerminalOpen = false;
            if (!vm.Projects.Any(item => item.Id == project))
                vm.Projects.Add(new ProjectOption(project, "Details grip fixture", "Local", root));
            window = new MainWindow { Width = 950, Height = 730, DataContext = vm };
            var toolbar = window.FindControl<Button>("ClosedPanelDetailsButton")!;
            var popup = window.FindControl<Popup>("DetailsPopup")!;
            window.Show(); window.Activate();
            var details = Open();
            var layout = details.FindControl<StackPanel>("ThreadDetailsBlockHost")!;
            var sections = new[] { "Workspace", "Diagnostics", "Git", "Relationships" }
                .Select(name => details.FindControl<StackPanel>("ThreadDetails" + name + "Section")!).ToArray();
            Require(Ordered(sections) && reader.ReadSetting(layoutKey) is null && Unchanged(), "default native Details order and exact retained local source");
            var workspace = sections[0];
            var diagnostics = sections[1];
            var start = Gutter(diagnostics);
            var target = Gutter(workspace);
            Require(start.Host == target.Host && start.Point.Y - target.Point.Y > 20,
                "actual native details visible grip lane geometry is vertically separated");
            // A stationary click may not authorize any layout change.
            start.Host.MouseMove(start.Point);
            start.Host.MouseDown(start.Point, MouseButton.Left);
            start.Host.MouseUp(start.Point, MouseButton.Left);
            Pump(100);
            Require(Ordered(sections) && reader.ReadSetting(layoutKey) is null && Unchanged(),
                "stationary gutter press is not a drag and preserves exact source");
            Console.WriteLine("native details grip preflight: mounted local workspace and diagnostics, physical non-action gutter hits, exact default order and absent layout setting");
            Drag(diagnostics, workspace, null);
            if (Ordered(sections) && reader.ReadSetting(layoutKey) is null)
                Console.WriteLine("native details grip old outcome: physical diagnostics-to-workspace gutter drag leaves real section order and storage unchanged");
            Require(Ordered([diagnostics, workspace, sections[2], sections[3]]) &&
                LayoutMatches("diagnostics", "workspace", "git", "relationships"),
                "native details grip red: physical diagnostics-to-workspace drag must move the mounted sections and persist their exact native order");
            var saved = reader.ReadSetting(layoutKey);
            Require(Unchanged(), "drag changes only section ordering");
            Close();
            details = Open();
            Require(Ordered([diagnostics, workspace, sections[2], sections[3]]) &&
                LayoutMatches("diagnostics", "workspace", "git", "relationships") && reader.ReadSetting(layoutKey) == saved,
                "reopening exact local Details retains same mounted sections and persisted order");
            Drag(workspace, diagnostics, saved);
            Require(Ordered(sections) && LayoutMatches() && Unchanged(),
                "reverse physical drag restores canonical empty default order without editing thread or queue");
            Close();
            details = Open();
            Require(Ordered(sections) && LayoutMatches() && Unchanged(), "reopen retains canonical default");
            Console.WriteLine("native details grip accepted: stationary no-write, physical drag and reverse, canonical default, exact local ownership unchanged");

            bool Ordered(Control[] expected) => layout.Children.SequenceEqual(expected, ReferenceEqualityComparer.Instance);
            bool LayoutMatches(params string[] expected)
            {
                if (reader.ReadSetting(layoutKey) is not { } raw) return false;
                using var json = JsonDocument.Parse(raw);
                return Guid.TryParseExact(json.RootElement.GetProperty("revision").GetString(), "N", out _) &&
                    json.RootElement.GetProperty("order").EnumerateArray().Select(value => value.GetString()).SequenceEqual(expected);
            }
            bool Unchanged() => reader.ReadSetting(preference) == shared &&
                reader.ReadSetting("project.location:" + project) == root && reader.ReadSetting("providers.enableUpdateChecks") == "false" &&
                reader.ReadComposerDraft(owner.ThreadId) == draft && reader.ReadComposerDraft(sibling.ThreadId) == siblingDraft &&
                reader.ReadComposerQueue().Count == 0 && reader.GetThread(owner.ThreadId)?.Turns is [var retained] &&
                retained.TurnId == turn.TurnId && retained.UserMessage == "Saved question" && retained.AssistantMarkdown == "Saved response" && reader.GetThread(sibling.ThreadId)?.Turns.Count == 0 &&
                vm.ActiveThread?.ThreadId == owner.ThreadId;
            ThreadDetails Open()
            {
                WaitFor(() => window.IsActive && !popup.IsOpen && toolbar.IsEffectivelyVisible && toolbar.Bounds.Width > 0 &&
                    vm.ActiveThread?.ThreadId == owner.ThreadId && vm.CanConfigureRecordedThreadDetails,
                    "native narrow Details button owns the exact current local session");
                Click(window, toolbar);
                WaitFor(() => popup.IsOpen && popup.Child is ThreadDetails { IsEffectivelyVisible: true },
                    "physical click mounts real Details popup");
                return (ThreadDetails)popup.Child!;
            }
            void Close()
            {
                Click(window, toolbar);
                WaitFor(() => !popup.IsOpen, "physical Details close");
            }
            (TopLevel Host, Point Point) Gutter(Control section)
            {
                TopLevel? host = null;
                Point? point = null;
                WaitFor(() =>
                {
                    if (!popup.IsOpen || !details.IsEffectivelyVisible || !section.IsEffectivelyVisible ||
                        !ReferenceEquals(section.Parent, layout) || section.Bounds.Height < 20 || layout.Bounds.Width < 36 ||
                        TopLevel.GetTopLevel(section) is not { } mounted ||
                        !ReferenceEquals(mounted, TopLevel.GetTopLevel(layout)) ||
                        section.TranslatePoint(default, layout) is not { } corner ||
                        layout.TranslatePoint(new Point(4, corner.Y + 12), mounted) is not { } sample ||
                        mounted.InputHitTest(sample) is not Visual hit ||
                        !(ReferenceEquals(hit, details) || details.IsVisualAncestorOf(hit)) ||
                        hit.GetVisualAncestors().Prepend(hit).Any(visual => visual is Button)) return false;
                    host = mounted;
                    point = sample;
                    return true;
                }, "actual physical left gutter point at section top +12 DIP is mounted and not an action button");
                return (host!, point!.Value);
            }
            void Drag(Control sourceSection, Control targetSection, string? expectedBefore)
            {
                var from = Gutter(sourceSection);
                var to = Gutter(targetSection);
                Require(ReferenceEquals(from.Host, to.Host) && Math.Abs(from.Point.Y - to.Point.Y) > 20,
                    "physical drag stays in the same mounted native card");
                var middle = new Point(from.Point.X, from.Point.Y + (to.Point.Y - from.Point.Y) / 2);
                from.Host.MouseMove(from.Point);
                from.Host.MouseDown(from.Point, MouseButton.Left);
                from.Host.MouseMove(middle, RawInputModifiers.LeftMouseButton);
                from.Host.MouseMove(to.Point, RawInputModifiers.LeftMouseButton);
                Pump(60);
                Require(reader.ReadSetting(layoutKey) == expectedBefore && Unchanged(),
                    "physical hover preview cannot persist any layout before release");
                from.Host.MouseUp(to.Point, MouseButton.Left);
                Pump(150);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            Environment.SetEnvironmentVariable("PATH", previousPath);
        }
    }
}
