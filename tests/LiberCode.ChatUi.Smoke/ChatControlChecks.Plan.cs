using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void PlanDisclosure()
    {
        const string inert = "[literal link](https://example.invalid/fake) <script>synthetic</script>";
        var longLine = new string('p', 920) + inert;
        const string tail = "Plan tail that is not in the CRLF preview";
        var crlf = string.Join("\r\n", Enumerable.Range(1, 21).Select(index => $"- Step {index}").Append(tail));
        var shortPlan = Plan(inert, "direct-short");
        var card = new ProviderTurnPlanView { DataContext = Plan(crlf, "direct-crlf") };
        var window = new Window { Width = 645, Height = 545, Content = new ScrollViewer { Content = card } };
        window.Show();
        try
        {
            Pump(125);
            var text = card.FindControl<FindTextBlock>("SearchPlanProposal")!;
            var toggle = card.FindControl<Button>("PlanDisclosureButton")!;
            Require(toggle.IsEffectivelyVisible && text.Text == string.Join("\r\n",
                Enumerable.Range(1, 10).Select(index => $"- Step {index}")), "CRLF proposal shows an exact 10-line folded prefix");
            Click(window, toggle);
            Require(text.Text == crlf && toggle.Content as string is "收起计划" or "Collapse plan", "explicit expansion preserves the complete CRLF proposal");

            // With full content the toggle can be below the viewport. Bring it back before the next intentional activation.
            toggle.BringIntoView();
            Pump(100);
            Click(window, toggle);
            Require(text.Text is { } prefix && !prefix.Contains(tail, StringComparison.Ordinal), "explicit collapse hides the tail again");
            card.DataContext = Plan(longLine, "direct-long");
            Pump(120);
            Require(toggle.IsEffectivelyVisible && text.Text == longLine[..600], "character-heavy single-line proposal is bounded while collapsed");
            toggle.BringIntoView();
            Pump(100);
            Click(window, toggle);
            Require(text.Text == longLine && card.GetVisualDescendants().OfType<MarkdownBody>().Count() == 0,
                "full expansion preserves literal markup without rendering it or creating active links");

            // Frozen T3 ProposedPlanCard.browser.test.tsx:20 uses a title
            // followed by exactly 21 rows separated by bare CR, not CRLF.
            var steps = Enumerable.Range(1, 21).Select(index => $"- Step {index}").ToArray();
            var bareCrBody = string.Join('\r', steps);
            card.DataContext = Plan("# Plan\r" + bareCrBody, "direct-bare-cr");
            Pump(120);
            Require(card.FindControl<FindTextBlock>("ProposalTitle") is { Text: "Plan", IsEffectivelyVisible: true } &&
                    toggle.IsEffectivelyVisible && toggle.Content as string is ("展开计划" or "Expand plan") &&
                    text.Text == string.Join('\r', steps.Take(10)),
                "the real plan card collapses the bare-CR fixture and omits Step 21");
            toggle.BringIntoView();
            Pump(100);
            Click(window, toggle);
            Require(text.IsEffectivelyVisible && text.Text == bareCrBody &&
                    toggle.Content as string is ("收起计划" or "Collapse plan"),
                "explicit expansion shows Step 21 and keeps the literal bare-CR body");

            card.DataContext = shortPlan;
            Pump(120);
            Require(!toggle.IsEffectivelyVisible && text.Text == inert, "short proposals do not get unnecessary disclosure controls");
        }
        finally
        {
            window.Close();
        }

        static ProviderTurnPlan Plan(string body, string id) => new(ProviderTurnPlanKind.Proposal, id, "", [], body);
    }
}
