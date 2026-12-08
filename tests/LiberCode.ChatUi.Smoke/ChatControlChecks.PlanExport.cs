using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task PlanExport()
    {
        var body = "\r\n# My Plan\r\n\r\n## Summary\r\n\r\n" +
            string.Join("\r\n", Enumerable.Range(1, 24).Select(index => $"  - Step {index} "))
            + "\r\nEnd 🧩 [literal](https://example.invalid)  \r\n";
        var plan = new ProviderTurnPlan(ProviderTurnPlanKind.Proposal, "plan-export", "", [], body);
        var card = new ProviderTurnPlanView { DataContext = plan };
        var window = new Window { Width = 650, Height = 620, Content = card };
        window.Show();
        try
        {
            Pump(135);
            var text = card.FindControl<FindTextBlock>("SearchPlanProposal")!;
            var copy = card.FindControl<Button>("CopyPlanButton")!;
            var save = card.FindControl<Button>("SavePlanButton")!;
            var status = card.FindControl<TextBlock>("PlanExportStatus")!;
            var title = card.FindControl<TextBlock>("ProposalTitle")!;
            Require(title is { Text: "My Plan", IsEffectivelyVisible: true },
                $"native card moves the title to its visible header, observed '{title.Text}'");
            Require(text.Text is { } shown && shown.StartsWith("  - Step 1 ", StringComparison.Ordinal) &&
                !shown.Contains("Summary", StringComparison.Ordinal) && !shown.Contains("Step 24", StringComparison.Ordinal),
                "native plan omits the duplicate summary and stays collapsed before export");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Headless clipboard unavailable.");
            await clipboard.SetTextAsync("before explicit copy");
            Require(await clipboard.TryGetTextAsync() == "before explicit copy", "display does not write anything to clipboard");
            Require(copy.Focus(NavigationMethod.Tab), "copy plan is keyboard reachable");
            Click(window, copy);
            Pump(65);
            Require(await clipboard.TryGetTextAsync() == body && text.Text != body, "copy preserves the full original whitespace and unrestricted text without expanding");

            var chooser = typeof(ProviderTurnPlanView).GetProperty("SavePlanBytesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            using var fakeFile = new MemoryStream(512);
            await fakeFile.WriteAsync(Encoding.UTF8.GetBytes(new string('x', 512)));
            var choice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = 0;
            var opens = 0;
            chooser.SetValue(card, (Func<TopLevel, byte[], Task<bool>>)(async (_, snapshot) =>
            {
                opens++;
                if (!await choice.Task) return false;
                await ProviderPlanMarkdownExport.WriteAsync(fakeFile, snapshot);
                writes++;
                return true;
            }));
            Click(window, save);
            Pump(65);
            Require(opens == 1 && writes == 0 && fakeFile.Length == 512, "explicit Save opens a picker without writing before selection");
            choice.SetResult(false);
            Pump(100);
            Require(writes == 0 && fakeFile.Length == 512 && !status.IsVisible, "cancel never edits the chosen file or claims success");

            choice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Click(window, save);
            Pump(65);
            Require(opens == 2 && writes == 0, "a later explicit Save opens a new picker");
            card.DataContext = plan with { ProposedMarkdown = "replacement provider plan, never exported" };
            choice.SetResult(true);
            Pump(125);
            Require(writes == 1 && fakeFile.ToArray().SequenceEqual(Encoding.UTF8.GetBytes(body)) &&
                !status.IsVisible, "confirmed local export is exact and immutable even if a new plan becomes visible");
        }
        finally { window.Close(); }
    }
}
