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
    internal static void NativeLocalStaleSettingsScopeBoundaries()
    {
        // Final-only local ownership boundaries: same-ID replacement, stale native
        // menu witness and reentrant retirement during a real project edit.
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
            var replacement = new ProjectOption(a.Id, "Scoped replacement A", "local", Path.Combine(fixture.FullName, "A2"),
                configuration: new ProjectConfiguration { Workspace = "local" });
            var replacementBefore = replacement.Configuration;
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
            bool removeOnWrite = false;
            Action<ProjectOption, ProjectConfiguration> projectWrite = (owner, config) =>
            {
                projectWrites.Add((owner, config));
                if (removeOnWrite && ReferenceEquals(owner, replacement)) projects.Remove(replacement);
            };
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
                var staleAOption = PickScope(scopeA);
                WaitFor(() => OwnedScope(scopeA, a.Name, "独立工作树") && Unchanged(),
                    "actual native keyboard selected original A and its own exact row");
                var retiredA = CurrentRow()!;
                projects[projects.IndexOf(a)] = replacement;
                RequireUnavailable("same-id replacement retires original project rather than rearming its identifier");
                retiredA.Value = "当前检出";
                Pump(80);
                Require(Unchanged() && !ReferenceEquals(CurrentRow(), retiredA),
                    "old original A row is retired and cannot write");
                InvokeStale(staleAOption);
                RequireUnavailable("captured stale A native option cannot select replacement with same ID");
                Require(Unchanged() && replacement.Configuration == replacementBefore && b.Configuration == bBefore,
                    "retired callback had zero writes and did not modify either current project");
                Console.WriteLine("native local scope boundary replacement: old same-ID option and retired row cannot rearm or write");

                var staleBOption = PickScope(scopeB);
                WaitFor(() => OwnedScope(scopeB, b.Name, "当前检出") && Unchanged(),
                    "actual current B option explicitly restores independently scoped local editor");
                var retiredB = CurrentRow()!;

                // Remote classification is only synthetic metadata. The old
                // remote option is displayed but never selected or executed.
                const string remoteToken = "Project:scope-remote";
                var remote = new ProjectOption("scope-remote", "Retired remote witness", "offline.invalid",
                    Path.Combine(fixture.FullName, "remote"), configuration: new ProjectConfiguration { RemoteHost = "offline.invalid" });
                var localFromRemote = new ProjectOption(remote.Id, "Replacement local witness", "local",
                    Path.Combine(fixture.FullName, "local-witness"), configuration: new ProjectConfiguration { Workspace = "local" });
                projects.Add(remote);
                var staleRemote = CaptureScope(remoteToken);
                Require(remote.IsRemote && !localFromRemote.IsRemote && OwnedScope(scopeB, b.Name, "当前检出") && Unchanged(),
                    "displayed remote witness is synthetic and never activated, current B remains owner");
                projects[projects.IndexOf(remote)] = localFromRemote;
                InvokeStale(staleRemote);
                Require(OwnedScope(scopeB, b.Name, "当前检出") && ReferenceEquals(CurrentRow(), retiredB) && Unchanged(),
                    "retired remote witness cannot acquire local replacement sharing its identifier");
                projects.Remove(localFromRemote);
                Require(OwnedScope(scopeB, b.Name, "当前检出") && ReferenceEquals(CurrentRow(), retiredB) && Unchanged(),
                    "disposing unrelated synthetic projects preserves current owner without a write or provider action");
                Console.WriteLine("native local scope boundary classification: obsolete remote option cannot acquire same-ID local replacement");

                PickScope(scopeA);
                WaitFor(() => OwnedScope(scopeA, replacement.Name, "当前检出") && Unchanged(),
                    "actual fresh same-ID replacement choice explicitly restores its own row");
                Require(!ReferenceEquals(CurrentRow(), retiredA) && !ReferenceEquals(CurrentRow(), retiredB),
                    "fresh explicit project scope never reuses retired A or B editor objects");
                var replacementRow = CurrentRow()!;
                InvokeStale(staleBOption);
                Require(OwnedScope(scopeA, replacement.Name, "当前检出") && ReferenceEquals(CurrentRow(), replacementRow) && Unchanged(),
                    "stale callback from another previously selected scope cannot supersede the current selection");
                retiredB.Value = "独立工作树";
                Pump(80);
                Require(Unchanged() && b.Configuration == bBefore,
                    "retired B row cannot affect fake project or device receipts");
                Console.WriteLine("native local scope boundary generation: fresh menu selection succeeds, older B option and row remain retired");

                removeOnWrite = true;
                PickValue(WorkspaceControl()!, replacementRow, "独立工作树");
                WaitFor(() => projectWrites.Count == 1 && ReferenceEquals(projectWrites[0].Project, replacement) &&
                    projectWrites[0].Configuration == (replacementBefore with { Workspace = "worktree" }) &&
                    !projects.Contains(replacement), "actual current editor emitted exactly one owned project receipt before reentrant removal");
                RequireUnavailable("reentrant project retirement preserves unavailable scope and feedback after callback");
                replacementRow.Value = "当前检出";
                Pump(80);
                Require(projectWrites.Count == 1 && writes.Count == 0 && stored.Count == 1 && stored[key] == "local" &&
                    a.Configuration == aBefore && b.Configuration == bBefore && projects.SequenceEqual([b]),
                    "reentrant retirement never allows a second project or device receipt from its retired editor");
                Console.WriteLine("native local scope boundary reentry: exact one current project receipt; reentrant owner removal retires editor and leaves no fallback write");

                PickScope(deviceOption);
                WaitFor(() => settings.ScopeMenuItems.SingleOrDefault(option => option.IsSelected)?.Value == deviceOption &&
                    ReferenceEquals(CurrentRow(), deviceRow) && WorkspaceControl() is { IsEffectivelyEnabled: true } &&
                    settings.ScopePrimaryLabel == deviceLabel,
                    "explicit native keyboard device choice restores its own original editor");
                Require(writes.Count == 0 && projectWrites.Count == 1 && stored[key] == "local" && projects.SequenceEqual([b]),
                    "explicit recovery alone cannot write and cannot revive the removed owner");
                Console.WriteLine("native local scope boundaries accepted: same-ID, stale generation and retired rows, reentrant owner removal, explicit Device recovery");

                bool OwnedScope(string token, string label, string value) =>
                    settings.ScopeMenuItems.SingleOrDefault(option => option.IsSelected)?.Value == token &&
                    settings.ScopePrimaryLabel == label &&
                    Primary() is { } chip && AutomationProperties.GetName(chip) == label &&
                    CurrentRow() is { } row && !ReferenceEquals(row, deviceRow) && row.Value == value &&
                    WorkspaceControl() is { IsEffectivelyEnabled: true } editor && ReferenceEquals(editor.DataContext, row);

                void RequireUnavailable(string reason)
                {
                    WaitFor(() => settings.SelectedPage?.Name == "Threads" &&
                        Primary() is { IsEffectivelyVisible: true } chip && AutomationProperties.GetName(chip) == settings.ScopePrimaryLabel &&
                        settings.ScopePrimaryLabel != deviceLabel && !settings.ScopeMenuItems.Any(option => option.IsSelected) &&
                        WorkspaceControl()?.IsEffectivelyEnabled != true && settings.HasThreadWorkspaceFeedback, reason);
                }

                void InvokeStale(SettingsMenuOption witness)
                {
                    // Only a retained obsolete callback is invoked directly. All
                    // accepted choices above use mounted native keyboard input.
                    var select = typeof(SettingsViewModel).GetMethod("SelectProjectScope", hidden,
                        binder: null, types: [typeof(SettingsMenuOption)], modifiers: null)
                        ?? throw new InvalidOperationException("missing exact native stale-menu owner gate");
                    select.Invoke(settings, [witness]);
                    Pump(80);
                }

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

                SettingsMenuOption CaptureScope(string token)
                {
                    var trigger = ActivateScope(() => Primary() is { } chip &&
                        AutomationProperties.GetName(chip) == settings.ScopePrimaryLabel ? chip : null,
                        "current primary scope chip opens actual menu for an obsolete witness");
                    var flyout = trigger.Flyout as Flyout ?? throw new InvalidOperationException("scope trigger has no native flyout");
                    Button? choice = null;
                    WaitFor(() => flyout.IsOpen && flyout.Content is Control panel &&
                        (choice = panel.GetVisualDescendants().OfType<Button>()
                            .SingleOrDefault(button => button.IsEffectivelyVisible && Equals(button.Tag, token))) is
                            { IsEffectivelyEnabled: true, Bounds: { Width: > 0, Height: > 0 } },
                        "native menu displays the exact synthetic remote option");
                    var witness = choice!.DataContext as SettingsMenuOption ??
                        throw new InvalidOperationException("native menu item lacks exact option witness");
                    Require(witness.Value == token && Equals(choice.Tag, token),
                        "captured obsolete candidate belongs to the actually displayed native option");
                    // Close without selecting the remote project.
                    flyout.Hide();
                    WaitFor(() => !flyout.IsOpen, "native witness menu closed without activation");
                    return witness;
                }

                SettingsMenuOption PickScope(string token)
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
                    var witness = choice!.DataContext as SettingsMenuOption ??
                        throw new InvalidOperationException("native menu item lacks exact option witness");
                    Require(witness.Value == token && Equals(choice.Tag, token),
                        "captured stale candidate is the actual displayed registered option");
                    ActivateScope(() => flyout.IsOpen && flyout.Content is Control panel
                        ? panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                            button.IsEffectivelyVisible && Equals(button.Tag, token)) : null,
                        "exact registered scope choice owns native popup keyboard focus");
                    WaitFor(() => !flyout.IsOpen, "native keyboard scope choice closes the native popup");
                    return witness;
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
                        Console.WriteLine($"native local scope reentrant keyboard diagnostic: selections={selections};row={row.Value};display={row.DisplayValue};mounted={ReferenceEquals(WorkspaceControl(), combo)};selectedIndex={combo.SelectedIndex};selectedItem={combo.SelectedItem};projectWrites={projectWrites.Count};exactOwner={projectWrites.Count == 1 && ReferenceEquals(projectWrites[0].Project, replacement)};exactConfiguration={projectWrites.Count == 1 && projectWrites[0].Configuration == (replacementBefore with { Workspace = "worktree" })};ownerRemoved={!projects.Contains(replacement)};deviceWrites={writes.Count};deviceUnchanged={stored.Count == 1 && stored[key] == "local"};feedback={settings.HasThreadWorkspaceFeedback};deviceSelected={settings.ScopeMenuItems.Any(option => option.IsSelected && option.Value == deviceOption)};currentEditor={WorkspaceControl() is { IsEffectivelyEnabled: true }}");
                        Require(row.Value == canonical && row.DisplayValue == label,
                            "one actual keyboard Down selects the exact adjacent canonical workspace choice");
                        if (ReferenceEquals(WorkspaceControl(), combo))
                        {
                            Require(selections == 1 && ReferenceEquals(combo.DataContext, row) && !combo.IsDropDownOpen &&
                                combo.SelectedIndex == offset && Equals(combo.SelectedItem, label),
                                "a still-mounted workspace editor observes one exact native keyboard selection");
                        }
                        else
                        {
                            // Synchronous owner removal retires the visual before
                            // its routed SelectionChanged can be delivered. The
                            // exact persisted-intent receipt must instead prove
                            // the one native key reached the original owner.
                            Require(selections == 0 && combo.SelectedIndex == -1 && combo.SelectedItem is null &&
                                projectWrites.Count == 1 && ReferenceEquals(projectWrites[0].Project, replacement) &&
                                projectWrites[0].Configuration == (replacementBefore with { Workspace = "worktree" }) &&
                                !projects.Contains(replacement) && !ReferenceEquals(CurrentRow(), row) &&
                                writes.Count == 0 && stored.Count == 1 && stored[key] == "local" &&
                                settings.HasThreadWorkspaceFeedback &&
                                !settings.ScopeMenuItems.Any(option => option.IsSelected) &&
                                WorkspaceControl() is not { IsEffectivelyEnabled: true },
                                "reentrant retirement clears the visual only after its exact single owned receipt, with no fallback write");
                        }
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
