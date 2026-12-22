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
using LiberCode.Core.Projects;
using LiberCode.Views;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ThreadLinkPicker.logic.test.ts:6, local active/archived title
    // search slice in the native issue-link route with no current conversation.
    // No remote catalog is used; an explicit link is saved only to the synthetic local store.
    internal static void NativeLocalIssueThreadPickerSelection()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string draftText = "Keep the unsent project draft";
        var fixture = Directory.CreateTempSubdirectory("native-issue-picker-selection-");
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        MainWindowViewModel? vm = null;
        MainWindow? window = null;
        try
        {
            Require(OperatingSystem.IsLinux() &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GH_REPO")) &&
                Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "",
                "the isolated Linux fixture explicitly disables application updates and external Git routes");
            // Linked inspector may ask for source-control metadata. Never let
            // its ordinary background route invoke a real GitHub CLI.
            var bin = fixture.CreateSubdirectory("bin");
            var inertGh = Path.Combine(bin.FullName, "gh");
            File.WriteAllText(inertGh, "#!/bin/sh\nexit 71\n");
            File.SetUnixFileMode(inertGh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("PATH", bin.FullName + Path.PathSeparator + oldPath);
            var root = fixture.CreateSubdirectory("project").FullName;
            Require(!Directory.Exists(Path.Combine(root, ".git")), "the registered local project is an ordinary non-Git fixture");
            var database = Path.Combine(fixture.FullName, "desktop.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
                ("project.location:fixture", root)]);
            store.WriteSetting(ProjectConfiguration.SettingKey("fixture"), new ProjectConfiguration { DefaultModel = Selection }.Serialize());
            var release = store.CreateThread("fixture", "Fixture", "Release notes", Selection);
            var deploy = store.CreateThread("fixture", "Fixture", "Deploy fix", Selection);
            var oldPlan = store.CreateThread("fixture", "Fixture", "Old plan", Selection);
            var state = new ThreadUiState(false, false, false, null, true, null, null, null);
            store.WriteThreadUiStates([new(deploy.ThreadId, state with { IsArchived = true }),
                new(oldPlan.ThreadId, state with { IsArchived = true })]);
            vm = new MainWindowViewModel(store) { ActiveThread = release };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            window = new MainWindow { Width = 1500, Height = 900, DataContext = vm };
            window.Show();
            window.Activate();
            Pump(220);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var fresh = sidebar.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                AutomationProperties.GetName(button) is "新建会话" or "New conversation");
            Press(fresh, "physical new conversation with the sole local project");
            WaitFor(() => vm.ActiveThread is null && vm.IsNamedProjectDraft &&
                vm.DraftProject?.Id == "fixture" && input.IsEffectivelyVisible && input.IsFocused,
                "the actual new conversation action opens a named unsent project draft");
            window.KeyTextInput(draftText);
            WaitFor(() => input.Text == draftText && vm.ComposerText == draftText,
                "the actual named draft owns the inserted unsent text");
            var inspectorButton = window.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.ToggleRightPanelCommand));
            Press(inspectorButton, "physical inspector toggle on the unsent draft");
            WaitFor(() => vm.IsRightPanelOpen && inspector.IsEffectivelyVisible && vm.IsInspectorGuide,
                "the ordinary named draft opens the actual inspector launcher");
            var linked = inspector.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.SelectInspectorTabCommand) &&
                Equals(button.CommandParameter, "Linked"));
            Press(linked, "physical Linked inspector launcher");
            WaitFor(() => vm.IsLinkedItemsTab && vm.IsRightPanelOpen && inspector.IsEffectivelyVisible,
                "the actual linked inspector is naturally mounted for the unsent named draft");
            var issue = inspector.GetVisualDescendants().OfType<Expander>().Single(expander => expander.IsEffectivelyVisible &&
                expander.Header is "本机 Issue 会话" or "Local Issue Conversations");
            if (!issue.IsExpanded)
            {
                ToggleButton? header = null;
                try
                {
                    // Fluent2's actual template may use another part name.
                    // In a collapsed Expander its own visible ToggleButton
                    // is the header; require its genuine owned pointer hit.
                    WaitFor(() =>
                    {
                        var candidates = issue.GetVisualDescendants().OfType<ToggleButton>().Where(button =>
                            button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                            ReferenceEquals(button.FindAncestorOfType<Expander>(), issue) && Hit(button) is not null).ToArray();
                        return candidates.Length == 1 && (header = candidates[0]) is not null;
                    }, "the exact collapsed local Issue expander has one real physically hittable header toggle");
                }
                finally
                {
                    var actual = string.Join(",", issue.GetVisualDescendants().OfType<ToggleButton>()
                        .Select(button => $"{button.Name}:{button.IsEffectivelyVisible}:{button.IsEffectivelyEnabled}:{Hit(button) is not null}"));
                    Console.WriteLine($"native local issue picker disclosure preflight: expanded={issue.IsExpanded}; toggle={header?.Name}; observed={actual}");
                }
                Press(header!, "physical local Issue association disclosure");
            }
            WaitFor(() => issue.IsExpanded && issue.GetVisualDescendants().OfType<TextBox>().Count(box =>
                box.IsEffectivelyVisible) == 4, "the four real local issue identity fields are mounted");
            var fields = issue.GetVisualDescendants().OfType<TextBox>().Where(box => box.IsEffectivelyVisible).ToArray();
            foreach (var (field, text) in fields.Zip(new[] { "linear", "issues.example.invalid", "eng", "ENG-7" }))
            {
                PressText(field);
                window.KeyTextInput(text);
                WaitFor(() => field.Text == text, "the actual local issue field accepts its inert identity text");
            }
            Require(vm.LocalIssueTracker == "linear" && vm.LocalIssueHost == "issues.example.invalid" &&
                vm.LocalIssueScope == "eng" && vm.LocalIssueKey == "ENG-7",
                "the represented issue identity is exact, not a remote lookup");
            var action = issue.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.LinkActiveThreadToLocalIssueCommand));
            Retained();
            Console.WriteLine("native local issue picker preflight: actual unsent named draft, linked inspector, four exact local issue fields and existing association action; no links");
            Press(action, "physical existing Issue association action with no current thread");
            var search = Search();
            if (search is null && vm.ActiveThread is null && vm.ComposerText == draftText &&
                store.FindLocalIssueThreads("linear", "issues.example.invalid", "eng", "ENG-7").Count == 0)
                Console.WriteLine("native local issue picker old outcome: association action with no current conversation opens no title picker and changes no links");
            Require(search is not null, "native local issue picker red: the existing association action without a current conversation must offer a local title picker");
            WaitFor(() => search!.IsFocused, "the mounted title picker owns actual keyboard focus");
            var results = issue.GetVisualDescendants().OfType<ItemsControl>().Single(control =>
                control.Name == "LocalIssueThreadPickerResults" && control.IsEffectivelyVisible);
            SearchQuery("release", ["Release notes"]);
            SearchQuery("deploy", []);
            SearchQuery("old plan", []);
            SearchQuery("release", ["Release notes"]);
            // Separate synthetic-store gate: one explicit real candidate click.
            // No service call, prompt, or unrelated draft/thread mutation.
            var candidate = results.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && AutomationProperties.GetName(button) == "Release notes");
            Press(candidate, "physical selection of the exact eligible Release notes row");
            WaitFor(() => Search() is null && store.FindLocalIssueThreads("linear", "issues.example.invalid", "eng", "ENG-7") is
                [{ ThreadId: var linkedThreadId }] && linkedThreadId == release.ThreadId,
                "the exact explicit local selection saves once and retires the picker");
            Retained(release.ThreadId);
            Console.WriteLine("native local issue picker selection accepted: physical exact local candidate saves one link and retains unsent draft");

            TextBox? Search() => issue.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(box =>
                box.Name == "LocalIssueThreadPickerSearch" && box.IsEffectivelyVisible);
            void SearchQuery(string query, string[] expected)
            {
                Require(search!.IsFocused, "the actual local picker search remains focused");
                window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
                window.KeyTextInput(query);
                WaitFor(() => search.Text == query && results.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible).Select(AutomationProperties.GetName).SequenceEqual(expected),
                    "the actual local title filter shows only the exact unarchived matching candidate");
            }
            void Retained(string? expectedLink = null)
            {
                using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                var states = observer.ReadThreadUiStates();
                var locations = observer.ReadProjectLocations();
                Require(locations.Count == 1 && locations.TryGetValue("fixture", out var storedRoot) &&
                    storedRoot == root && states.GetValueOrDefault(release.ThreadId)?.IsArchived != true &&
                    states.GetValueOrDefault(deploy.ThreadId)?.IsArchived == true &&
                    states.GetValueOrDefault(oldPlan.ThreadId)?.IsArchived == true,
                    "the real saved project and unarchived Release / archived Deploy and Old plan states are exact");
                Require(vm.ActiveThread is null && vm.IsNamedProjectDraft &&
                    vm.DraftProject is { Id: "fixture", IsRemote: false, IsArchived: false } project && project.Location == root &&
                    vm.ComposerText == draftText && input.Text == draftText &&
                    observer.ListThreads().Select(t => t.ThreadId).ToHashSet(StringComparer.Ordinal)
                        .SetEquals([release.ThreadId, deploy.ThreadId, oldPlan.ThreadId]) &&
                    observer.ListThreads().All(t => t.ProjectId == "fixture" && t.Turns.Count == 0) && observer.ReadComposerQueue().Count == 0 &&
                    observer.FindLocalIssueThreads("linear", "issues.example.invalid", "eng", "ENG-7").Select(row => row.ThreadId)
                        .SequenceEqual(expectedLink is null ? Array.Empty<string>() : [expectedLink]),
                    "the preview or explicit selected association leaves project, threads, queue and unsent draft intact");
            }
            void Press(Button button, string reason)
            {
                button.BringIntoView();
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && Hit(button) is not null, reason);
                var point = Hit(button)!.Value;
                window.MouseMove(point);
                Pump(35);
                Require(Hit(button) is not null, reason);
                point = Hit(button)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump(150);
            }
            Point? Hit(Control control)
            {
                if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || control.Bounds.Width <= 0 ||
                    control.Bounds.Height <= 0) return null;
                foreach (var x in new[] { .5, .25, .75 })
                foreach (var y in new[] { .5, .25, .75 })
                    if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), window) is { } point &&
                        window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)))
                        return point;
                return null;
            }
            void PressText(TextBox field)
            {
                field.BringIntoView();
                WaitFor(() => Hit(field) is not null, "actual local Issue identity field owns its pointer hit");
                var point = Hit(field)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                WaitFor(() => field.IsFocused, "actual local Issue identity field takes keyboard focus");
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            Environment.SetEnvironmentVariable("PATH", oldPath);
            fixture.Delete(recursive: true);
        }
    }
}
