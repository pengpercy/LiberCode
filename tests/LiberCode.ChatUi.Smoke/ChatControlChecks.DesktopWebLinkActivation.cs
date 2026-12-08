using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Diagnostics;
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

        FailedItemsDoNotStopLaterReviews();
        CloseDropsPendingAndCancelsActiveReview();
        DrainIncludesWorkReceivedDuringReview();

        // Frozen packages/shared/src/DrainableWorker.test.ts:22–49.
        static void FailedItemsDoNotStopLaterReviews()
        {
            var folder = Directory.CreateTempSubdirectory("libercode-inbox-diagnostics-");
            var window = FixtureMainWindow();
            try
            {
                var diagnostic = new LocalDiagnosticLog(folder.FullName);
                using var inbox = CreateInbox(code => diagnostic.Write(code));
                var accepted = new List<string>();
                ChatBrowserLink.SetLauncher(window, url =>
                {
                    switch (url.AbsolutePath)
                    {
                        case "/fail": throw new IOException("private synthetic failure");
                        case "/die": throw new ApplicationException("private synthetic defect");
                        case "/interrupt": throw new OperationCanceledException("private synthetic interruption");
                        default: accepted.Add(url.AbsolutePath); break;
                    }
                });
                inbox.Attach(window);
                window.Show();
                foreach (var path in new[] { "fail", "die", "interrupt", "ok" })
                    inbox.Receive(new Uri("https://example.invalid/" + path));
                var drained = inbox.DrainAsync();
                Require(!drained.IsCompleted, "modal queue has an active busy period");
                foreach (var path in new[] { "fail", "die", "interrupt", "ok" })
                {
                    var review = WaitForReview(window, "https://example.invalid/" + path);
                    Click(review, Button(review, "OpenReviewedWebLink"));
                }
                WaitForDrain(drained);
                Require(accepted.SequenceEqual(["/ok"]), "only the successful later item completes the mock handoff");
                var lines = File.ReadAllLines(folder.GetFiles("*.log").Single().FullName);
                Require(lines.Select(line => line.Split(' ', 2)[1]).SequenceEqual(
                    ["desktop.web-link.launch-failed", "desktop.web-link.review-failed"]),
                    "one fixed diagnostic per failure, no private URL/exception content, and no diagnostic for interruption");
            }
            finally
            {
                if (window.IsVisible) window.Close();
                folder.Delete(recursive: true);
            }
        }

        // Frozen packages/shared/src/DrainableWorker.test.ts:52–80.
        static void CloseDropsPendingAndCancelsActiveReview()
        {
            var diagnosticCodes = new List<string>();
            using var inbox = CreateInbox(diagnosticCodes.Add);
            var window = FixtureMainWindow();
            var launchCount = 0;
            ChatBrowserLink.SetLauncher(window, _ => launchCount++);
            try
            {
                inbox.Attach(window);
                window.Show();
                inbox.Receive(new Uri("https://example.invalid/block"));
                inbox.Receive(new Uri("https://example.invalid/later"));
                var active = WaitForReview(window, "https://example.invalid/block");
                var drained = inbox.DrainAsync();
                Require(!drained.IsCompleted, "active approval and a queued link are still outstanding");
                inbox.Dispose(); // The same queue lifecycle entry called by App's desktop Exit handler.
                inbox.Receive(new Uri("https://example.invalid/after-close"));
                WaitForDrain(drained);
                Require(inbox.DrainAsync().IsCompletedSuccessfully && !active.IsVisible &&
                    window.OwnedWindows.All(review => !review.IsVisible) && launchCount == 0 &&
                    diagnosticCodes.Count == 0, "scope close quietly cancels the active item, drops pending items, and declines later admissions");
            }
            finally { if (window.IsVisible) window.Close(); }
        }

        // Frozen packages/shared/src/DrainableWorker.test.ts:83–126.
        static void DrainIncludesWorkReceivedDuringReview()
        {
            var diagnosticCodes = new List<string>();
            using var inbox = CreateInbox(diagnosticCodes.Add);
            var window = FixtureMainWindow();
            var accepted = new List<string>();
            ChatBrowserLink.SetLauncher(window, url => accepted.Add(url.AbsolutePath));
            try
            {
                inbox.Attach(window);
                window.Show();
                inbox.Receive(new Uri("https://example.invalid/first"));
                var first = WaitForReview(window, "https://example.invalid/first");
                var drained = inbox.DrainAsync();
                inbox.Receive(new Uri("https://example.invalid/second"));
                Click(first, Button(first, "OpenReviewedWebLink"));
                var second = WaitForReview(window, "https://example.invalid/second");
                Require(!drained.IsCompleted && accepted.SequenceEqual(["/first"]) &&
                    ReferenceEquals(drained, inbox.DrainAsync()),
                    "drain waits for a new item received after observation starts but before the first review completes");
                Click(second, Button(second, "OpenReviewedWebLink"));
                WaitForDrain(drained);
                Require(accepted.SequenceEqual(["/first", "/second"]) && diagnosticCodes.Count == 0,
                    "both exact admissions complete in order before drain");
            }
            finally { if (window.IsVisible) window.Close(); }
        }

        static DesktopWebLinkActivation CreateInbox(Action<string> record) =>
            (DesktopWebLinkActivation)Activator.CreateInstance(typeof(DesktopWebLinkActivation),
                BindingFlags.Instance | BindingFlags.NonPublic, null, [record], null)!;

        static void WaitForDrain(Task task)
        {
            for (var i = 0; i < 30 && !task.IsCompleted; i++) Pump(20);
            Require(task.IsCompletedSuccessfully, "real native web-link inbox finished draining");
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
