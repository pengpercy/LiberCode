using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen packages/source-control-core/src/server/pullRequestChecks.test.ts:76:
    // CI/build success and Release/build failure at the same instant. Only
    // exact label disambiguation is in scope; the native input order and raw
    // check evidence are not replaced by the upstream failure-first sorter.
    internal static void NativePrDuplicateWorkflowCheck76()
    {
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }
                .All(key => Environment.GetEnvironmentVariable(key) is null),
            "isolated native synthetic PR display, no credentials or outbound Git");
        const string draft = "Independent unsent synthetic draft.";
        const string repo = "fixture/duplicate-workflow";
        const string raw = """
            [
              {"number":7,"title":"Frozen workflow duplicate","state":"OPEN",
               "url":"https://fixture.invalid/fixture/duplicate-workflow/pull/7",
               "body":"Already received synthetic passive snapshot.",
               "statusCheckRollup":[
                 {"__typename":"CheckRun","name":"build","workflowName":"CI","status":"COMPLETED","conclusion":"SUCCESS","completedAt":"2026-08-11T16:00:00Z"},
                 {"__typename":"CheckRun","name":"build","workflowName":"Release","status":"COMPLETED","conclusion":"FAILURE","completedAt":"2026-08-11T16:00:00Z"}]},
              {"number":8,"title":"Same workflow rerun","state":"OPEN","statusCheckRollup":[
                 {"__typename":"CheckRun","name":"build","workflowName":"CI","status":"COMPLETED","conclusion":"SUCCESS"},
                 {"__typename":"CheckRun","name":"build","workflowName":"CI","status":"COMPLETED","conclusion":"FAILURE"}]},
              {"number":9,"title":"Unique check","state":"OPEN","statusCheckRollup":[
                 {"__typename":"CheckRun","name":"lint","workflowName":"CI","status":"COMPLETED","conclusion":"SUCCESS"}]},
              {"number":10,"title":"Missing workflow","state":"OPEN","statusCheckRollup":[
                 {"__typename":"CheckRun","name":"build","workflowName":"CI","status":"COMPLETED","conclusion":"SUCCESS"},
                 {"__typename":"CheckRun","name":"build","status":"COMPLETED","conclusion":"FAILURE"}]},
              {"number":11,"title":"Unsafe workflow","state":"OPEN","statusCheckRollup":[
                 {"__typename":"CheckRun","name":"build","workflowName":"CI","status":"COMPLETED","conclusion":"SUCCESS"},
                 {"__typename":"CheckRun","name":"build","workflowName":"Release\u0001","status":"COMPLETED","conclusion":"FAILURE"}]},
              {"number":12,"title":"Conflicting raw qualified name","state":"OPEN","statusCheckRollup":[
                 {"__typename":"CheckRun","name":"build","workflowName":"CI","status":"COMPLETED","conclusion":"SUCCESS"},
                 {"__typename":"CheckRun","name":"build","workflowName":"Release","status":"COMPLETED","conclusion":"FAILURE"},
                 {"__typename":"CheckRun","name":"Release / build","workflowName":"Other","status":"COMPLETED","conclusion":"SUCCESS"}]},
              {"number":13,"title":"Mixed legacy status","state":"OPEN","statusCheckRollup":[
                 {"__typename":"CheckRun","name":"build","workflowName":"CI","status":"COMPLETED","conclusion":"SUCCESS"},
                 {"__typename":"StatusContext","context":"build","workflowName":"Release","state":"FAILURE"}]},
              {"number":14,"title":"Malformed optional escaped surrogate","state":"OPEN","statusCheckRollup":[
                 {"__typename":"CheckRun","name":"build","workflowName":"CI","status":"COMPLETED","conclusion":"SUCCESS"},
                 {"__typename":"CheckRun","name":"build","workflowName":"Release\uD800","status":"COMPLETED","conclusion":"FAILURE"},
                 {"__typename":"CheckRun\uD800","name":"build","workflowName":"Other","status":"COMPLETED","conclusion":"SUCCESS"}]},
              {"number":15,"title":"No checks peer","state":"OPEN","statusCheckRollup":[]}
            ]
            """;
        // Existing native parser, literal received JSON only. No service is
        // constructed or invoked; the passive resulting rows are mounted
        // as the exact own data of an ordinary synthetic native PR list.
        var parsed = GitHubSourceControlService.ParsePullRequestDetailsJson(raw, repo).ToArray();
        Require(parsed.Select(row => row.Number).SequenceEqual(Enumerable.Range(7, 9)) &&
            parsed.All(row => row.Repository == repo && row.Author == ""),
            "exact parser retains all synthetic rows and no author avatar is authorized");
        var originalChecks = parsed.Select(row => row.Checks?.ToArray() ?? []).ToArray();
        var originalData = originalChecks.Select(items =>
            items.Select(check => (check.Name, check.Status, check.Conclusion)).ToArray()).ToArray();
        Require(originalData[0].SequenceEqual(new[]
            {
                ("build", "COMPLETED", "SUCCESS"), ("build", "COMPLETED", "FAILURE")
            }) &&
            originalData[1].SequenceEqual(originalData[0]) &&
            originalData[2].SequenceEqual(new[] { ("lint", "COMPLETED", "SUCCESS") }) &&
            originalData[3].SequenceEqual(originalData[0]) &&
            originalData[4].SequenceEqual(originalData[0]) &&
            originalData[5].SequenceEqual(originalData[0].Concat(new[] { ("Release / build", "COMPLETED", "SUCCESS") })) &&
            originalData[6].SequenceEqual(new[] { ("build", "COMPLETED", "SUCCESS"), ("build", "FAILURE", "") }) &&
            originalData[7].SequenceEqual(originalData[0].Concat(new[] { ("build", "COMPLETED", "SUCCESS") })) &&
            originalData[8].Length == 0,
            "exact literal check names, outcomes, original row order and raw conflict controls reached the native parser");
        var passing = parsed.Select(PullRequestListProjection.MatchesPassingOrUnknownChecks).ToArray();
        var ranked = PullRequestListProjection.Rank(parsed).ToArray();
        Require(passing.SequenceEqual(new[] { false, false, true, false, false, false, false, false, true }) &&
            ranked.Select(row => row.Number).SequenceEqual(new[] { 9, 7, 8, 10, 11, 12, 13, 14, 15 }),
            "raw target and controls retain the exact existing passing-filter vector and stable native ranking");

        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("pr-duplicate-workflow-76", "Fixture", "Read-only synthetic PR", Selection);
        var events = engine.GetEvents(thread.ThreadId).ToArray();
        var previousLanguage = UiText.LanguagePreference;
        var vm = new MainWindowViewModel(engine, staticPreview: true)
        {
            ActiveThread = thread,
            ActiveRightPanelTab = "PR",
            IsRightPanelOpen = true,
            PullRequestQuery = "",
            OnlyPassingOrUnknownChecks = false
        };
        vm.Settings.StopProviderBackgroundRefresh();
        UiText.SetLanguage("English");
        vm.ComposerText = draft;
        Require(vm.IsStaticPreview && !vm.IsImportedPreview && vm.Providers.Count == 0,
            "static ordinary native fixture cannot execute a provider");
        var loaded = parsed.Select(row => new PullRequestItemViewModel(row)).ToArray();
        foreach (var row in loaded) vm.InspectorRecentPullRequests.Add(row);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 950, Height = 850, Content = panel };
        var launches = 0;
        ChatBrowserLink.SetLauncher(window, _ => Interlocked.Increment(ref launches));
        try
        {
            window.Show();
            window.Activate();
            WaitFor(() => vm.IsRightPanelOpen && vm.IsPullRequestTab && vm.IsPullRequestListVisible &&
                loaded.All(row => RowButton(row) is not null),
                "actual static passive native list mounts all exact parsed source rows");
            Require(Immutable(), "actual passive list retains exact parsed source and independent conversation");
            var target = loaded[0];
            var dark = Application.Current!.RequestedThemeVariant == ThemeVariant.Dark;
            Color SuccessInk() => Color.Parse(dark ? "#83D89B" : "#1D7436");
            Color DangerInk() => Color.Parse(dark ? "#FF9792" : "#B32226");

            // Refusals and unrelated PRs must remain raw on both OLD and FINAL.
            for (var i = 1; i < loaded.Length - 1; i++)
            {
                Select(loaded[i]);
                var names = Measure(loaded[i]);
                Require(names.SequenceEqual(originalData[i].Select(check => check.Name)) && Immutable(),
                    "unambiguous noncollision or conservative ambiguous controls preserve raw visible labels: " + loaded[i].Title);
            }
            Select(loaded[^1]);
            WaitFor(() => vm.SelectedPullRequest == loaded[^1] &&
                loaded.All(source => source.Checks.All(check => Name(check) is null)) && !loaded[^1].HasChecks,
                "empty peer has no prior mounted check labels");
            Require(Immutable(), "control PR changes never publish model or conversation mutations");
            Console.WriteLine("Native PR duplicate workflow check 76 controls: unique, same-workflow, missing, unsafe, raw-name collision, legacy status, malformed optional metadata and empty peer retain original labels and raw state.");

            Select(target);
            var shown = Measure(target);
            var first = CheckRow(target.Checks[0]);
            var second = CheckRow(target.Checks[1]);
            var firstGlyph = first.Children.OfType<SymbolIcon>().Single();
            var secondGlyph = second.Children.OfType<SymbolIcon>().Single();
            var firstStatus = first.Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 2);
            var secondStatus = second.Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 2);
            var aggregate = panel.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text =>
                text.IsEffectivelyVisible && text.Text == target.ChecksStatusSummary &&
                text.GetVisualParent() is StackPanel parent && parent.Children.OfType<SymbolIcon>().Any());
            Require(aggregate is not null && aggregate.Foreground is ISolidColorBrush { Color: var aggregateInk } &&
                aggregateInk == DangerInk() && firstStatus.Text == "Passed" && secondStatus.Text == "Failed" &&
                firstGlyph.IconKey == "CheckIcon" && secondGlyph.IconKey == "CircleAlertIcon" &&
                firstGlyph.Stroke is ISolidColorBrush { Color: var green } && green == SuccessInk() &&
                secondGlyph.Stroke is ISolidColorBrush { Color: var red } && red == DangerInk() &&
                target.HasFailingChecks && target.ChecksStatusSummary == "1 check failing · 1 of 2" &&
                Immutable(),
                "two exact mounted native status rows retain their opposite status/glyph/tone, raw evidence and aggregate");
            Console.WriteLine("Native PR duplicate workflow check 76 preflight: exact frozen CI/Release build outcomes from the existing literal parser; physical read-only Summary labels, distinct success/failure and unchanged evidence.");
            Console.WriteLine("Native PR duplicate workflow check 76 measured: " + string.Join(" | ", shown));
            if (shown.SequenceEqual(new[] { "build", "build" }))
                Console.WriteLine("Native PR duplicate workflow check 76 old outcome: both actual distinct-workflow status rows have the same visible build label.");
            Require(shown.SequenceEqual(new[] { "CI / build", "Release / build" }),
                "Native PR duplicate workflow check 76 regression: distinct explicitly supplied workflows with one shared check name must have distinct passive visible labels");
            Select(loaded[^1]);
            WaitFor(() => vm.SelectedPullRequest == loaded[^1] && target.Checks.All(check => Name(check) is null),
                "physical navigation to empty peer retires both prior check labels");
            Select(target);
            Require(Measure(target).SequenceEqual(new[] { "CI / build", "Release / build" }) && Immutable(),
                "physical return remounts only the qualified exact target labels without changing original state");
            Console.WriteLine("Native PR duplicate workflow check 76 accepted: exact current CI / build and Release / build passive labels distinguish original check rows; source order/outcomes and conservative controls unchanged.");

            bool Immutable() => vm.IsStaticPreview && vm.Providers.Count == 0 &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft &&
                engine.GetEvents(thread.ThreadId).SequenceEqual(events) &&
                engine.GetThread(thread.ThreadId) is { Turns.Count: 0 } &&
                Volatile.Read(ref launches) == 0 &&
                vm.InspectorRecentPullRequests.SequenceEqual(loaded) &&
                parsed.Select(PullRequestListProjection.MatchesPassingOrUnknownChecks).SequenceEqual(passing) &&
                PullRequestListProjection.Rank(parsed).SequenceEqual(ranked) &&
                loaded.Select((row, i) => ReferenceEquals(row.Model, parsed[i]) &&
                    row.Checks.Count == originalChecks[i].Length &&
                    row.Checks.Zip(originalChecks[i]).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                    row.Checks.Select(c => (c.Name, c.Status, c.Conclusion)).SequenceEqual(originalData[i])).All(value => value);

            Button? RowButton(PullRequestItemViewModel row) =>
                panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.SelectPullRequestCommand) && ReferenceEquals(b.CommandParameter, row));

            TextBlock? Name(PullRequestCheckItem check) => panel.GetVisualDescendants().OfType<TextBlock>()
                .SingleOrDefault(t => t.IsAttachedToVisualTree() && t.IsEffectivelyVisible &&
                    ReferenceEquals(t.DataContext, check) && Grid.GetColumn(t) == 1 &&
                    t.GetVisualParent() is Grid row && row.Children.OfType<SymbolIcon>().Any());

            Grid CheckRow(PullRequestCheckItem check) => Name(check)?.GetVisualParent() as Grid ??
                throw new InvalidOperationException("actual exact native check row is missing");

            string[] Measure(PullRequestItemViewModel owner)
            {
                Require(ReferenceEquals(vm.SelectedPullRequest, owner) && owner.HasChecks &&
                    vm.IsPrSummarySubTab, "the actual current read-only PR Summary owns these rows");
                if (!vm.IsPrChecksExpanded)
                    Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.TogglePrChecksExpandedCommand)));
                WaitFor(() => owner.Checks.All(check => Name(check) is { Bounds.Width: > 0 }),
                    "every actual native check label has its exact observed row reference");
                var names = panel.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => owner.Checks.Any(check => ReferenceEquals(Name(check), t))).ToArray();
                Require(names.Length == owner.Checks.Count && names.Select(t => t.DataContext)
                    .Zip(owner.Checks).All(pair => ReferenceEquals(pair.First, pair.Second)),
                    "actual native display order remains the same previously observed source order");
                foreach (var name in names)
                {
                    name.BringIntoView();
                    Pump(80);
                    var row = name.GetVisualParent() as Grid ?? throw new InvalidOperationException("actual measured row grid missing");
                    var status = row.Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 2);
                    var icon = row.Children.OfType<SymbolIcon>().Single();
                    Require(name.IsEffectivelyVisible && name.IsAttachedToVisualTree() && name.Bounds.Width > 0 &&
                        name.TranslatePoint(new Point(name.Bounds.Width / 2, name.Bounds.Height / 2), window) is { } point &&
                        point.X >= 0 && point.X <= window.Bounds.Width && point.Y >= 0 && point.Y <= window.Bounds.Height &&
                        ReferenceEquals(row.DataContext, name.DataContext) && ReferenceEquals(status.DataContext, name.DataContext) &&
                        icon.IsEffectivelyVisible && icon.Bounds.Width > 0,
                        "physically measured native label/status/glyph belong to the same original visible row");
                }
                Require(Immutable(), "only passive visible labels were measured, all loaded source and owner remain unchanged");
                return names.Select(t => t.Text ?? "").ToArray();
            }

            void Select(PullRequestItemViewModel row)
            {
                if (vm.SelectedPullRequest is not null)
                {
                    Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)));
                    WaitFor(() => vm.SelectedPullRequest is null && vm.IsPullRequestListVisible,
                        "actual physical Back restores the local passive PR list");
                }
                WaitFor(() => RowButton(row) is not null, "actual native list contains exact source row");
                Press(RowButton(row)!);
                WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, row) && vm.IsPrSummarySubTab,
                    "actual physical selection opens the exact PR Summary");
            }

            void Press(Control target)
            {
                target.BringIntoView();
                Point point = default;
                WaitFor(() => target.IsEffectivelyVisible && target.IsEffectivelyEnabled && target.IsArrangeValid &&
                    target.Bounds.Width > 0 && target.Bounds.Height > 0 &&
                    window.InputHitTest(point = Center(target, window)) is Visual hit &&
                    (ReferenceEquals(hit, target) || target.IsVisualAncestorOf(hit)),
                    "actual measured physical pointer targets the exact current native control");
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump(100);
            }
        }
        finally
        {
            ChatBrowserLink.SetLauncher(window, null);
            window.Close();
            vm.CloseOrchestration();
            UiText.SetLanguage(previousLanguage);
        }
    }
}
