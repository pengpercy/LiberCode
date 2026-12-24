using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLocalStaleSettingsScope()
    {
        // Frozen settingsScope.test.ts:91 (5995061a5ebd4aab): an explicit stale
        // local project target must not silently become a writable device target.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string workspaceName = "新会话默认工作区";
        const string deviceOption = "Device";
        const string scopeA = "Project:scope-a";
        const string scopeB = "Project:scope-b";
        var fixture = Directory.CreateTempSubdirectory("lc-stale-local-settings-");
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture.CreateSubdirectory("empty").FullName);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "isolated mounted settings fixture has updates disabled");
            // Only a synthetic local settings object, never a live project,
            // provider session, repository, filesystem scan or project deletion.
            var unused = Path.Combine(fixture.FullName, "unused");
            var a = new ProjectOption("scope-a", "Scoped A", "local", Path.Combine(fixture.FullName, "A"),
                configuration: new ProjectConfiguration { Workspace = "worktree" });
            var b = new ProjectOption("scope-b", "Scoped B", "local", Path.Combine(fixture.FullName, "B"),
                configuration: new ProjectConfiguration { Workspace = "local" });
            var aBefore = a.Configuration;
            var bBefore = b.Configuration;
            var projects = new ObservableCollection<ProjectOption> { a, b };
            var settings = new SettingsViewModel([], [], new ProviderSetup(unused), new ProviderSecrets(unused), projects);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            var key = ProjectConfiguration.DeviceThreadWorkspaceKey;
            var stored = new Dictionary<string, string>(StringComparer.Ordinal) { [key] = "local" };
            var writes = new List<(string Key, string? Mode)>();
            var projectWrites = new List<(ProjectOption Project, ProjectConfiguration Configuration)>();
            Func<string, string?> read = name => stored.GetValueOrDefault(name);
            Action<string, string?> write = (name, mode) =>
            {
                writes.Add((name, mode));
                if (mode is null) stored.Remove(name);
                else stored[name] = mode;
            };
            Action<ProjectOption, ProjectConfiguration> projectWrite = (owner, config) => projectWrites.Add((owner, config));
            typeof(SettingsViewModel).GetMethod("BindThreadWorkspaceDefaults", hidden)!.Invoke(settings, [read, write]);
            typeof(SettingsViewModel).GetEvent("ProjectConfigurationChanged", hidden)!.GetAddMethod(nonPublic: true)!
                .Invoke(settings, [projectWrite]);
            settings.OpenPage("Threads");
            var window = new SettingsWindow { Width = 1040, Height = 860, DataContext = settings };
            try
            {
                window.Show(); window.Activate(); Pump(250);
                WaitFor(() => window.IsVisible && settings.SelectedPage?.Name == "Threads" && WorkspaceControl() is { IsEffectivelyEnabled: true },
                    "actual SettingsWindow mounted the device Threads default editor");
                var deviceRow = CurrentRow()!;
                var deviceLabel = settings.ScopePrimaryLabel;
                Require(deviceRow.Value == "当前检出" && settings.ScopeMenuItems.Single(option => option.IsSelected).Value == deviceOption &&
                    Primary() is { } deviceChip && AutomationProperties.GetName(deviceChip) == deviceLabel && Unchanged(),
                    "actual device view has the exact local original default, with no setting receipt");
                var observations = new List<(string Case, bool DeviceSelected, bool DeviceEditor, bool AnyEditor, bool Safe)>();

                // First invalidate A by a synthetic configuration change (no archive action).
                SelectA();
                var retired = CurrentRow()!;
                a.Configuration = aBefore with { Archived = true };
                Observe("archive", retired);
                // Simulate the target becoming available again; only an explicit
                // mounted menu selection should grant a fresh editable owner.
                a.Configuration = aBefore;
                SelectA();
                retired = CurrentRow()!;
                // Then invalidate exactly that owner by a synthetic collection
                // removal (never call RemoveProject or delete any local files).
                projects.Remove(a);
                Observe("remove", retired);
                Require(projects.SequenceEqual([b]) && a.Configuration == aBefore && b.Configuration == bBefore &&
                    Unchanged(), "both exact invalidations preserve the unaffected project, local default and zero writes");

                Console.WriteLine("native stale local settings preflight: mounted Threads editor native keyboard scope selection chose exact A twice; synthetic archive/removal retired A, zero local or project receipts");
                foreach (var observation in observations)
                    Console.WriteLine($"native stale local settings observed {observation.Case}: device-selected={observation.DeviceSelected};device-editor={observation.DeviceEditor};any-editor={observation.AnyEditor};safe={observation.Safe}");
                if (!observations.All(observation => observation.Safe))
                {
                    if (observations.All(observation => observation is { DeviceSelected: true, DeviceEditor: true, AnyEditor: true, Safe: false }))
                        Console.WriteLine("native stale local settings mismatch: both retired local targets silently widened to the mounted writable device default");
                    Require(false, "native stale local settings red: an invalid explicitly selected project must never silently expose another writable scope");
                }

                // An explicit user choice can still recover the device. Verify
                // the real editor writes exactly its fake receipt, not A/B.
                PickScope(deviceOption);
                WaitFor(() => settings.ScopeMenuItems.SingleOrDefault(option => option.IsSelected)?.Value == deviceOption &&
                    ReferenceEquals(CurrentRow(), deviceRow) && WorkspaceControl() is { IsEffectivelyEnabled: true } &&
                    settings.ScopePrimaryLabel == deviceLabel, "explicit native keyboard Device selection restores its own mounted editor");
                PickValue(WorkspaceControl()!, deviceRow, "独立工作树");
                WaitFor(() => writes.SequenceEqual([(key, "worktree")]) && stored[key] == "worktree" &&
                    projectWrites.Count == 0 && deviceRow.Value == "独立工作树",
                    "the only write receipt follows explicit recovery and belongs exactly to the device");
                Require(b.Configuration == bBefore && a.Configuration == aBefore && projects.SequenceEqual([b]),
                    "recovery never reselects or writes the retired project, or the other project automatically");
                Console.WriteLine("native stale local settings accepted: both stale scopes unavailable; only explicit Device recovery writes its exact fake receipt");

                bool Unchanged() => writes.Count == 0 && projectWrites.Count == 0 && stored.Count == 1 && stored[key] == "local";
                SettingRowViewModel? CurrentRow() => settings.SelectedPage?.Cards.SelectMany(card => card.Rows)
                    .SingleOrDefault(row => row.Name == workspaceName);
                ComboBox? WorkspaceControl() => window.GetVisualDescendants().OfType<ComboBox>()
                    .SingleOrDefault(box => box.IsEffectivelyVisible && box.DataContext is SettingRowViewModel row &&
                        row.Name == workspaceName && ReferenceEquals(row, CurrentRow()));
                Button? Primary() => window.GetVisualDescendants().OfType<Grid>()
                    .Where(grid => grid.Name == "SectionScope" && grid.IsEffectivelyVisible && ReferenceEquals(grid.DataContext, settings.SelectedPage))
                    .SelectMany(grid => grid.GetVisualDescendants().OfType<Button>())
                    .SingleOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("scopeChip") && Grid.GetColumn(button) == 1);

                void SelectA()
                {
                    PickScope(scopeA);
                    WaitFor(() => settings.ScopeMenuItems.SingleOrDefault(option => option.IsSelected)?.Value == scopeA &&
                        settings.ScopePrimaryLabel == a.Name && Primary() is { } chip &&
                        AutomationProperties.GetName(chip) == a.Name &&
                        CurrentRow() is { Value: "独立工作树" } row && !ReferenceEquals(row, deviceRow) &&
                        WorkspaceControl() is { IsEffectivelyEnabled: true } editor &&
                        ReferenceEquals(editor.DataContext, row) && Equals(editor.SelectedItem, row.DisplayValue) && Unchanged(),
                        "native keyboard scope menu binds exact local A and its own visible worktree choice, not the device default");
                }

                void Observe(string kind, SettingRowViewModel stale)
                {
                    WaitFor(() => settings.SelectedPage?.Name == "Threads" && Primary() is { IsEffectivelyVisible: true } chip &&
                        AutomationProperties.GetName(chip) == settings.ScopePrimaryLabel &&
                        !settings.ScopeMenuItems.Any(option => option.Value == scopeA),
                        "actual Threads scope responds to removed/archived local A");
                    Pump(160);
                    stale.Value = "当前检出"; // retired object, never the mounted target
                    Pump(60);
                    Require(Unchanged() && !ReferenceEquals(CurrentRow(), stale),
                        "a delayed change to the retired setting row performs zero fake writes");
                    var chosen = settings.ScopeMenuItems.Where(option => option.IsSelected).Select(option => option.Value).ToArray();
                    var editor = WorkspaceControl();
                    var enabled = editor?.IsEffectivelyEnabled == true;
                    var selectedDevice = chosen.Contains(deviceOption, StringComparer.Ordinal);
                    var deviceEditor = enabled && ReferenceEquals(editor!.DataContext, deviceRow) &&
                        ReferenceEquals(CurrentRow(), deviceRow) && settings.ScopePrimaryLabel == deviceLabel;
                    var unavailable = !selectedDevice && !chosen.Contains(scopeB, StringComparer.Ordinal) &&
                        !chosen.Contains(scopeA, StringComparer.Ordinal) && !enabled && settings.ScopePrimaryLabel != deviceLabel &&
                        settings.HasThreadWorkspaceFeedback;
                    observations.Add((kind, selectedDevice, deviceEditor, enabled, unavailable));
                }

                void PickScope(string token)
                {
                    var trigger = ActivateScope(() => Primary() is { } chip &&
                        AutomationProperties.GetName(chip) == settings.ScopePrimaryLabel ? chip : null,
                        "current primary scope chip really owns native keyboard focus");
                    var flyout = trigger.Flyout as Flyout ?? throw new InvalidOperationException("scope trigger has no native flyout");
                    Button? choice = null;
                    WaitFor(() => flyout.IsOpen && flyout.Content is Control panel &&
                        (choice = panel.GetVisualDescendants().OfType<Button>()
                            .SingleOrDefault(button => button.IsEffectivelyVisible && Equals(button.Tag, token))) is
                            { IsEffectivelyEnabled: true, Bounds: { Width: > 0, Height: > 0 } },
                        "native scope popup has the exact intended registered choice");
                    ActivateScope(() => flyout.IsOpen && flyout.Content is Control panel
                        ? panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                            button.IsEffectivelyVisible && Equals(button.Tag, token)) : null,
                        "exact registered scope choice owns native popup keyboard focus");
                    WaitFor(() => !flyout.IsOpen, "native keyboard scope choice closes the native popup");
                }

                void PickValue(ComboBox combo, SettingRowViewModel row, string canonical)
                {
                    var current = Array.IndexOf(row.Options.ToArray(), row.Value);
                    var offset = Array.IndexOf(row.Options.ToArray(), canonical);
                    Require(current >= 0 && offset == current + 1 &&
                        row.DisplayOptions.Count == row.Options.Count && combo.SelectedIndex == current &&
                        Equals(combo.SelectedItem, row.DisplayValue) && Equals(combo.SelectedItem, row.DisplayOptions[current]),
                        "keyboard recovery starts at the exact preceding canonical and displayed workspace choice");
                    var label = row.DisplayOptions[offset];
                    TopLevel? host = null;
                    WaitFor(() => ReferenceEquals(WorkspaceControl(), combo) && ReferenceEquals(combo.DataContext, row) &&
                        combo is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsDropDownOpen: false } &&
                        TopLevel.GetTopLevel(combo) is { } top && combo.Focus(NavigationMethod.Tab) && combo.IsFocused &&
                        ReferenceEquals(top.FocusManager?.GetFocusedElement(), combo) && (host = top) is not null,
                        "exact current workspace ComboBox owns actual closed keyboard focus");
                    Require(ReferenceEquals(WorkspaceControl(), combo) && ReferenceEquals(combo.DataContext, row) &&
                        !combo.IsDropDownOpen && combo.IsFocused && ReferenceEquals(host!.FocusManager?.GetFocusedElement(), combo) &&
                        combo.SelectedIndex == current && Equals(combo.SelectedItem, row.DisplayValue),
                        "adjacent workspace selection stays owned until the actual Down key");
                    var selections = 0;
                    EventHandler<SelectionChangedEventArgs> selected = (_, args) =>
                    {
                        if (ReferenceEquals(args.Source, combo) && args.AddedItems.Count == 1 && Equals(args.AddedItems[0], label))
                            selections++;
                    };
                    combo.SelectionChanged += selected;
                    try
                    {
                        host!.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                        host.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                        Pump(100);
                        Require(selections == 1 && row.Value == canonical && row.DisplayValue == label,
                            "one actual keyboard Down selects the exact adjacent displayed and canonical workspace choice");
                        Require(ReferenceEquals(WorkspaceControl(), combo) && ReferenceEquals(combo.DataContext, row) &&
                            !combo.IsDropDownOpen && combo.SelectedIndex == offset && Equals(combo.SelectedItem, label),
                            "explicitly recovered device editor displays the exact native keyboard selection");
                    }
                    finally { combo.SelectionChanged -= selected; }
                }

                static Button ActivateScope(Func<Button?> currentOwner, string reason)
                {
                    Button? owner = null;
                    TopLevel? host = null;
                    WaitFor(() =>
                    {
                        if (currentOwner() is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                            Bounds: { Width: > 0, Height: > 0 } } button ||
                            TopLevel.GetTopLevel(button) is not { } top) return false;
                        if (!button.Focus(NavigationMethod.Tab) || !button.IsFocused ||
                            !ReferenceEquals(top.FocusManager?.GetFocusedElement(), button) ||
                            !ReferenceEquals(currentOwner(), button)) return false;
                        owner = button; host = top;
                        return true;
                    }, reason);
                    Require(ReferenceEquals(currentOwner(), owner) && owner!.IsFocused &&
                        ReferenceEquals(TopLevel.GetTopLevel(owner), host) &&
                        ReferenceEquals(host!.FocusManager?.GetFocusedElement(), owner),
                        "native keyboard focus remains on the exact freshly mounted scope owner");
                    var clicks = 0;
                    EventHandler<Avalonia.Interactivity.RoutedEventArgs> countClick = (_, args) =>
                    {
                        if (ReferenceEquals(args.Source, owner)) clicks++;
                    };
                    owner!.AddHandler(Button.ClickEvent, countClick, handledEventsToo: true);
                    try
                    {
                        host!.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                        host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                        Pump(100);
                        Require(clicks == 1, "real Space key activates exactly one current native scope button click");
                    }
                    finally { owner.RemoveHandler(Button.ClickEvent, countClick); }
                    return owner;
                }

                static Control Press(Func<Control?> currentOwner, string reason)
                {
                    Point point = default;
                    TopLevel? top = null;
                    Control? owner = null;
                    Control? requested = null;
                    string geometry = "owner not yet mounted";
                    try
                    {
                        WaitFor(() =>
                        {
                            var control = currentOwner();
                            if (control is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                                Bounds: { Width: > 0, Height: > 0 } } || TopLevel.GetTopLevel(control) is not { } root)
                            {
                                geometry = control is null ? "owner not mounted" :
                                    $"owner={control.GetType().Name}; bounds={control.Bounds}; visible={control.IsEffectivelyVisible};enabled={control.IsEffectivelyEnabled};top={TopLevel.GetTopLevel(control)?.GetType().Name}";
                                return false;
                            }
                            if (!ReferenceEquals(requested, control))
                            {
                                requested = control;
                                control.BringIntoView();
                                return false; // sample only after the request has had a layout pass
                            }
                            var samples = new List<string>();
                            var scroll = root.GetVisualDescendants().OfType<ScrollViewer>()
                                .SingleOrDefault(candidate => candidate.Name == "SettingsScroll");
                            var detail = root.GetVisualDescendants().OfType<ContentControl>()
                                .SingleOrDefault(candidate => candidate.Name == "SettingsDetail");
                            foreach (var y in new[] { .5, .85, .15 })
                                foreach (var x in new[] { .5, .85, .15 })
                                {
                                    if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), root) is not { } candidate)
                                    {
                                        samples.Add("no-transform");
                                        continue;
                                    }
                                    if (candidate.X < 0 || candidate.Y < 0 ||
                                        candidate.X >= root.ClientSize.Width || candidate.Y >= root.ClientSize.Height)
                                    {
                                        samples.Add($"{candidate}:outside-client");
                                        continue;
                                    }
                                    var hit = root.InputHitTest(candidate);
                                    samples.Add($"{candidate}:{hit?.GetType().Name ?? "none"}");
                                    if (hit is Visual visual &&
                                        (ReferenceEquals(visual, control) || control.IsVisualAncestorOf(visual)) &&
                                        ReferenceEquals(currentOwner(), control))
                                    {
                                        owner = control; point = candidate; top = root;
                                        return true;
                                    }
                                }
                            geometry = $"owner={control.GetType().Name};bounds={control.Bounds};top={root.GetType().Name};viewport={root.ClientSize};scrollBounds={scroll?.Bounds};scrollOffset={scroll?.Offset};detailBounds={detail?.Bounds};samples=[{string.Join(";", samples)}]";
                            return false;
                        }, reason);
                    }
                    catch (InvalidOperationException)
                    {
                        Console.WriteLine($"native stale local settings pointer diagnostic: {reason}; {geometry}");
                        throw;
                    }
                    Require(ReferenceEquals(currentOwner(), owner) && top!.InputHitTest(point) is Visual finalHit &&
                        (ReferenceEquals(owner, finalHit) || owner!.IsVisualAncestorOf(finalHit)),
                        "physical press still belongs to the freshly resolved native owner");
                    top!.MouseMove(point); top.MouseDown(point, MouseButton.Left); top.MouseUp(point, MouseButton.Left); Pump(100);
                    return owner!;
                }
            }
            finally
            {
                window.Close();
                typeof(SettingsViewModel).GetEvent("ProjectConfigurationChanged", hidden)!.GetRemoveMethod(nonPublic: true)!
                    .Invoke(settings, [projectWrite]);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            fixture.Delete(recursive: true);
        }
    }
}
