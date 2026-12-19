using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen proposedPlan.test.ts:20, adapted from T3's explicit 3-line
    // cutoff to the existing native literal 10-line preview threshold.
    internal static void NativeCollapsedPlanFence()
    {
        const string opener = "  ```ts";
        const string authoredCloser = "  ```";
        const string hiddenLine = "  const b = 2; // not part of the native prefix";
        const string exactHeading = "Literal proposed rollout";
        const string marker = "```";
        const string sentinel = "native plan clipboard sentinel";
        var rows = new[] { "- Step", opener, "  const a = 1;" }
            .Concat(Enumerable.Range(1, 7).Select(n => $"  const setup{n} = {n};"))
            .Concat(new[] { hiddenLine, authoredCloser, "", "Done." })
            .Concat(Enumerable.Range(1, 11).Select(n => $"Follow-up prose item {n}"))
            .ToArray();
        var body = string.Join("\r\n", rows);
        var stored = "# " + exactHeading + "\r\n\r\n" + body;
        var prefix = string.Join("\r\n", rows.Take(10));
        var plan = new ProviderTurnPlan(ProviderTurnPlanKind.Proposal, "native-literal-balanced-plan", "", [], stored);
        var activities = new List<TurnActivityItem>();
        Require(ProviderTurnPlanProjection.Apply(activities, plan, Time), "a real recorded proposal is applied to inert turn activities");
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture-plan-fence", "Fixture", "Literal plan fence", Selection);
        var turn = engine.AppendTurn(thread.ThreadId, "Prepare a rollout", "Independent final summary", Selection,
            activities, workLog: MakeWork(0));
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        var timeline = new MessagesTimeline { DataContext = vm };
        var window = new Window { Width = 1050, Height = 820, Content = timeline };
        try
        {
            window.Show(); window.Activate();
            WaitFor(() => window.IsActive && vm.ActiveTurns.Any(item => item.Record.TurnId == turn.TurnId),
                "the real current inert turn is mounted under the timeline owner");
            if (!vm.ActiveTurns.Single(item => item.Record.TurnId == turn.TurnId).ShowWorkDetails)
                PressButton(VisibleWorkHeader(timeline));
            WaitFor(() => Card() is { IsEffectivelyVisible: true }, "the real worked proposal card is visibly mounted");
            var card = Card()!;
            var proposal = card.FindControl<FindTextBlock>("SearchPlanProposal")!;
            var expand = card.FindControl<Button>("PlanDisclosureButton")!;
            var omission = card.FindControl<TextBlock>("PlanPreviewOmission")!;
            var copy = card.FindControl<Button>("CopyPlanButton")!;
            Require(proposal.Text == prefix && proposal.IsEffectivelyVisible && omission is
                { IsEffectivelyVisible: true, Text: "…" } && expand.IsEffectivelyVisible && copy.IsEffectivelyVisible &&
                card.FindControl<FindTextBlock>("ProposalTitle") is { Text: exactHeading, IsEffectivelyVisible: true } &&
                !card.GetVisualDescendants().OfType<MarkdownBody>().Any() && Unchanged(),
                "the actual collapsed literal plan still shows exactly ten original lines and retains the separate omission");
            Console.WriteLine("Native collapsed plan fence preflight: mounted literal 10-line TypeScript prefix, separate omission, exact saved proposal untouched.");
            var closer = card.FindControl<TextBlock>("PlanPreviewFenceCloser");
            Require(closer is { IsEffectivelyVisible: true, Text: authoredCloser },
                "W1214 red: clipped matched TypeScript fence needs a separate visual closer before the literal omission");
            var shared = closer!.Parent as StackPanel;
            Require(shared is not null && ReferenceEquals(proposal.Parent, shared) && ReferenceEquals(omission.Parent, shared) &&
                shared.Children.IndexOf(proposal) < shared.Children.IndexOf(closer) &&
                shared.Children.IndexOf(closer) < shared.Children.IndexOf(omission) &&
                closer is not SelectableTextBlock && !closer.IsHitTestVisible && !proposal.Text!.Contains(hiddenLine, StringComparison.Ordinal),
                "the synthetic marker is outside selectable/raw proposal text and before the omission, not a nested Markdown action");

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated clipboard.");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            PressButton(copy);
            WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == stored,
                "the actual Copy action from a collapsed card copies complete exact provider source including only its one authored closer");

            vm.OpenThreadFindCommand.Execute(null);
            var find = timeline.FindControl<TextBox>("ThreadFindField")!;
            WaitFor(() => find.IsEffectivelyVisible && find.IsFocused, "native Find owns the actual query editor");
            window.KeyTextInput(marker);
            var firstOffset = body.IndexOf(marker, StringComparison.Ordinal);
            var lastOffset = body.LastIndexOf(marker, StringComparison.Ordinal);
            WaitFor(() => vm.ThreadFindCount == "1/2" && vm.ActiveThreadFindHit is { } first &&
                first.TurnId == turn.TurnId && first.Offset == firstOffset && closer.IsEffectivelyVisible,
                "Find counts only the two real source markers, and does not expand for the visible authored opener");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            WaitFor(() => vm.ThreadFindCount == "2/2" && vm.ActiveThreadFindHit is { } second &&
                second.TurnId == turn.TurnId && second.Offset == lastOffset && !closer.IsEffectivelyVisible &&
                proposal.Text == body, "next match lands on the later real authored closing marker and not the synthetic line");
            vm.CloseThreadFindCommand.Execute(null);
            WaitFor(() => proposal.Text == prefix && closer.IsEffectivelyVisible && omission.IsEffectivelyVisible,
                "closing Find restores the ordinary folded state and its separate placeholder");

            PressButton(expand);
            WaitFor(() => !closer.IsEffectivelyVisible && !omission.IsEffectivelyVisible && proposal.Text == body &&
                proposal.Text.Contains(hiddenLine, StringComparison.Ordinal), "physical expansion shows exact raw authored content and hides all synthetic display lines");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            PressButton(copy);
            WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == stored && Unchanged(),
                "physical expanded Copy returns byte-identical CRLF source without rewriting stored history");
            Console.WriteLine("Native collapsed plan fence accepted: separate visual closer then omission; physical expansion and exact clipboard, only two authored Find hits.");

            ProviderTurnPlanView? Card() => timeline.GetVisualDescendants().OfType<ProviderTurnPlanView>()
                .FirstOrDefault(view => view.IsEffectivelyVisible && view.DataContext is ProviderTurnPlan item &&
                    item.ProposedMarkdown == stored);
            bool Unchanged() => engine.GetThread(thread.ThreadId)?.Turns is [var existing] &&
                existing.TurnId == turn.TurnId && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                existing.Activities.Any(row => row.Plan?.ProposedMarkdown == stored) && vm.QueuedPrompts.Count == 0;

            void PressButton(Button target)
            {
                target.BringIntoView();
                Pump(110);
                var point = Center(target, window);
                Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, target) ||
                    target.IsVisualAncestorOf(hit)), "the real plan action belongs to its measured mounted control");
                Click(window, target, 180);
            }
        }
        finally { window.Close(); }
    }
}
