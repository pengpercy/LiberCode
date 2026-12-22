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
    // Adversarial physical cancellation and revision guard for the native grip route.
    internal static void NativeThreadDetailsGripGuards()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-details-grip-guards-fixture";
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
            var grip = details.FindControl<Border>("ThreadDetailsDiagnosticsGrip")!;
            var lost = 0;
            grip.PointerCaptureLost += (_, _) => lost++;

            var cancel = BeginDrag(diagnostics, workspace);
            Require(grip.IsFocused && cancel.Host.InputHitTest(cancel.Target) is Visual,
                "actual grip owns keyboard focus while dragging");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(100);
            cancel.Host.MouseUp(cancel.Target, MouseButton.Left);
            Pump(120);
            Require(lost > 0 && Ordered(sections) && reader.ReadSetting(layoutKey) is null && Unchanged(),
                "physical Escape retires actual capture and release cannot save");
            if (!popup.IsOpen) details = Open();

            var outside = BeginDrag(diagnostics, workspace);
            var outsidePoint = new Point(2, 2);
            Require(outside.Host.InputHitTest(outsidePoint) is not Visual outsideHit ||
                !(ReferenceEquals(outsideHit, details) || details.IsVisualAncestorOf(outsideHit)),
                "actual release position is outside the mounted Details card");
            outside.Host.MouseMove(outsidePoint, RawInputModifiers.LeftMouseButton);
            outside.Host.MouseUp(outsidePoint, MouseButton.Left);
            Pump(120);
            Require(Ordered(sections) && reader.ReadSetting(layoutKey) is null && Unchanged(),
                "release outside the card cannot save any order");
            if (!popup.IsOpen) details = Open();

            var stale = BeginDrag(diagnostics, workspace);
            const string peerRevision = """{"revision":"11111111111111111111111111111111","order":[]}""";
            using (var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path))
                peer.WriteSetting(layoutKey, peerRevision);
            stale.Host.MouseUp(stale.Target, MouseButton.Left);
            Pump(120);
            Require(Ordered(sections) && reader.ReadSetting(layoutKey) == peerRevision && Unchanged(),
                "a newer exact peer revision is never overwritten by the old held gesture");
            var fresh = BeginDrag(diagnostics, workspace);
            fresh.Host.MouseUp(fresh.Target, MouseButton.Left);
            Pump(150);
            Require(Ordered([diagnostics, workspace, sections[2], sections[3]]) &&
                LayoutMatches("diagnostics", "workspace", "git", "relationships") &&
                reader.ReadSetting(layoutKey) != peerRevision && Unchanged(),
                "a new actual gesture may commit once after the stale capture is retired");
            Console.WriteLine("native details grip guards accepted: real Escape capture loss, outside release, stale peer CAS, fresh retry, exact thread unchanged");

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
            (TopLevel Host, Point Target) BeginDrag(Control sourceSection, Control targetSection)
            {
                var expectedBefore = reader.ReadSetting(layoutKey);
                var from = Gutter(sourceSection);
                var to = Gutter(targetSection);
                Require(ReferenceEquals(from.Host, to.Host) && Math.Abs(from.Point.Y - to.Point.Y) > 20 &&
                    from.Host.InputHitTest(from.Point) is Visual actual &&
                    (ReferenceEquals(actual, grip) || grip.IsVisualAncestorOf(actual)),
                    "physical drag begins on the exact dedicated diagnostics grip in the same mounted native card");
                var middle = new Point(from.Point.X, from.Point.Y + (to.Point.Y - from.Point.Y) / 2);
                from.Host.MouseMove(from.Point);
                from.Host.MouseDown(from.Point, MouseButton.Left);
                from.Host.MouseMove(middle, RawInputModifiers.LeftMouseButton);
                from.Host.MouseMove(to.Point, RawInputModifiers.LeftMouseButton);
                Pump(60);
                Require(reader.ReadSetting(layoutKey) == expectedBefore && Unchanged() &&
                    grip.Classes.Contains("dragSource"),
                    "actual held visual drag preview does not persist before release");
                return (from.Host, to.Point);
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
