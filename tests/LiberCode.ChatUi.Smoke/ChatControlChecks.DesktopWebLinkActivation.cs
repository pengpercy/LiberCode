using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;
using LiberCode.Helpers;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void DesktopWebLinkActivation()
    {
        // T3 apps/desktop/src/app/DesktopWebLinks.test.ts:63 (15a3ce8d)
        // "holds links until the renderer listens, then delivers them in order".
        // Use the native desktop inbox and real owned windows, without creating
        // an OS association or launching/fetching these synthetic URLs.
        using var inbox = new DesktopWebLinkActivation();
        var launched = new List<string>();
        var owner = FixtureMainWindow();
        Window? replacement = null;
        ChatBrowserLink.SetLauncher(owner, url => launched.Add(url.AbsoluteUri));
        try
        {
            inbox.Attach(owner);
            inbox.Receive(new Uri("https://example.invalid/first"));
            inbox.Receive(new Uri("https://example.invalid/second"));
            inbox.Receive(new Uri("file:///tmp/not-a-web-link"));
            inbox.Receive(new Uri("https://user:password@example.invalid/no-credentials"));
            Pump(100);
            Require(owner.OwnedWindows.Count == 0 && launched.Count == 0, "pre-ready links remain buffered and inert");
            owner.Show();
            var first = WaitForReview(owner, "https://example.invalid/first");
            Require(launched.Count == 0, "revealing the real first review is not browsing");
            Click(first, Button(first, "CancelReviewedWebLink"));
            var second = WaitForReview(owner, "https://example.invalid/second");
            Click(second, Button(second, "OpenReviewedWebLink"));
            Pump(100);
            Require(launched.SequenceEqual(["https://example.invalid/second"]) && owner.OwnedWindows.Count == 0,
                "only explicit approval launches the second exact destination; files and credentials never reach review");
            inbox.Receive(new Uri("http://example.invalid/third"));
            var third = WaitForReview(owner, "http://example.invalid/third");
            Click(third, Button(third, "CancelReviewedWebLink"));

            // L85 close/reopen buffering only: this manually supplied window is
            // not evidence that closing the last production window keeps the app alive.
            owner.Close();
            inbox.Receive(new Uri("https://example.invalid/after-close"));
            Pump(100);
            Require(launched.Count == 1, "closing the owner before receiving a link does not open anything");
            replacement = FixtureMainWindow();
            ChatBrowserLink.SetLauncher(replacement, url => launched.Add(url.AbsoluteUri));
            inbox.Attach(replacement);
            replacement.Show();
            var next = WaitForReview(replacement, "https://example.invalid/after-close");
            Click(next, Button(next, "CancelReviewedWebLink"));
            Require(launched.Count == 1, "queued link waits for replacement owner and doesn't browse without permission");
        }
        finally
        {
            replacement?.Close();
            if (owner.IsVisible) owner.Close();
        }

        static MainWindow FixtureMainWindow()
        {
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("activation-fixture", "Fixture", "Inbound URL", Selection);
            return new MainWindow
            {
                Width = 900, Height = 620,
                DataContext = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread }
            };
        }

        static Window WaitForReview(Window ownerWindow, string expected)
        {
            for (var cycle = 0; cycle < 25; cycle++)
            {
                Pump(20);
                if (ownerWindow.OwnedWindows.SingleOrDefault(item => item.Name == "DesktopWebLinkReview" && item.IsVisible) is not { } review) continue;
                Require(review.GetVisualDescendants().OfType<TextBox>().Single(item => item.Name == "ReviewedWebLinkAddress").Text == expected,
                    "inbound review preserves the destination and arrival order");
                return review;
            }
            throw new InvalidOperationException("No inbound review appeared for the ready owner.");
        }

        static Button Button(Window dialog, string name) =>
            dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);
    }
}
