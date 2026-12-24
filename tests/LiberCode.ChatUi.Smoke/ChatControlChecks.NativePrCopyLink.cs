using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Product-quality native gap: frozen T3 PullRequestActionsMenu.tsx:471-494
    // copies the displayed PR detail URL without launching it. No ledger change.
    internal static void NativePrCopyLink()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-pr-copy-link";
        const string sentinel = "Clipboard belongs to this isolated fixture.";
        var urls = new[]
        {
            "https://github.com/acme/web/pull/7",
            "https://GitHub.com/Acme/Web/pull/8",
            "https://github.com/acme/web/pull/%39",
            "https://github.com/other/web/pull/10"
        };
        var raw = JsonSerializer.Serialize(urls.Select((url, i) => new
        {
            number = i + 7, title = "Copy link fixture " + (i + 7), state = "OPEN",
            url, body = "Local inert PR snapshot."
        }));
        var root = Directory.CreateTempSubdirectory("native-pr-copy-link-");
        // The production external PR route uses xdg-open, independently of
        // ChatBrowserLink. A fixture-local inert witness stops any mistaken
        // click from reaching a real launcher and records that attempt.
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        var launcherBin = root.CreateSubdirectory("bin").FullName;
        var launcherLog = Path.Combine(root.FullName, "unexpected-launch");
        var launcher = Path.Combine(launcherBin, "xdg-open");
        var originalMarker = Environment.GetEnvironmentVariable("LIBERCODE_FIXTURE_PR_LAUNCH");
        var ui = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var language = ui.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var setLanguage = ui.GetMethod("SetLanguage")!;
        var previousLanguage = (string)language.GetValue(null)!;
        try
        {
            Require(OperatingSystem.IsLinux(), "isolated clipboard proof is Linux only");
            File.WriteAllText(launcher, "#!/bin/sh\n: > \"$LIBERCODE_FIXTURE_PR_LAUNCH\"\n");
            File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("LIBERCODE_FIXTURE_PR_LAUNCH", launcherLog);
            Environment.SetEnvironmentVariable("PATH", launcherBin + ":" + originalPath);
            setLanguage.Invoke(null, ["English"]);
            Require(Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }.All(key => Environment.GetEnvironmentVariable(key) is null),
                "offline PR clipboard fixture has no credentials, update work or outbound Git");
            var db = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var checkout = root.CreateSubdirectory("web").FullName;
            store.WriteSetting("project.location:" + project, checkout);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var thread = store.CreateThread(project, "Fixture", "Owned PR copy link", Selection);
            store.WriteComposerDraft(thread.ThreadId, "Keep local unsent draft.");
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(vm.Providers.Count == 0, "no configured provider can execute");
            setLanguage.Invoke(null, ["English"]);
            var reads = 0;
            var machine = new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                Require(directory == checkout, "only exact local fixture checkout may be observed");
                if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                    return Task.FromResult((0, "origin https://github.com/acme/web.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.TakeLast(2).SequenceEqual(["--repo", "github.com/acme/web"]),
                    "only existing inert exact repository list observation is admitted");
                Interlocked.Increment(ref reads);
                return Task.FromResult((0, raw, ""));
            });
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, new GitHubSourceControlService(machine));
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 950, Height = 850, Content = panel };
            var launches = 0;
            ChatBrowserLink.SetLauncher(window, _ => Interlocked.Increment(ref launches));
            try
            {
                window.Show(); window.Activate();
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => Volatile.Read(ref reads) > 0 && vm.IsRightPanelOpen && vm.IsPullRequestTab &&
                    vm.InspectorRecentPullRequests.Count == 4 && urls.Select((url,i) =>
                        vm.InspectorRecentPullRequests.Any(r => r.Number == i + 7 && r.Url == url &&
                            r.Model.Author == "" && (i < 2
                                ? r.Model.IssueReferenceRepository?.AbsoluteUri == "https://github.com/acme/web/"
                                : r.Model.IssueReferenceRepository is null))).All(v => v),
                    "exact live observed canonical peers plus malformed and foreign originals are loaded without author fetch");
                var rows = urls.Select((_,i) => vm.InspectorRecentPullRequests.Single(r => r.Number == i + 7)).ToArray();
                var readCount = Volatile.Read(ref reads);
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated clipboard");
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                string? ReadClipboard() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                Require(ReadClipboard() == sentinel, "isolated clipboard sentinel is present");
                // Visit every exact row first with the real Back/list click. A hidden or
                // disabled action on untrusted rows is refusal; do not invoke it indirectly.
                var available = new bool[4];
                for (var i = 0; i < rows.Length; i++)
                {
                    Select(rows[i]);
                    WaitFor(() => ExistingHeader(rows[i]) is { Bounds.Width: > 0 },
                        "exact selected repository/number link and source row still mount normally");
                    var action = CopyAction();
                    available[i] = action is { IsEffectivelyEnabled: true };
                    Require(ReadClipboard() == sentinel && Immutable(),
                        "selection alone has no clipboard, outbound or durable effect");
                }
                Select(rows[0]);
                WaitFor(() => ExistingHeader(rows[0]) is { Bounds.Width: > 0 },
                    "actual canonical first peer is selected again from invalid peer");
                Console.WriteLine("native PR copy link preflight: two exact canonical live originals, malformed and foreign rows physically selected, existing detail link mounted, clipboard sentinel and no action retained");
                if (available.All(v => !v) && CopyAction() is null)
                    throw new InvalidOperationException("native PR copy link red: selected canonical PR has no mounted copy-link affordance");
                Require(available.SequenceEqual(new[] { true, true, false, false }),
                    "copy action enabled only for exact canonical live originals");
                for (var i = 0; i < rows.Length; i++)
                {
                    Select(rows[i]);
                    WaitFor(() => ExistingHeader(rows[i]) is { Bounds.Width: > 0 },
                        "actual selected header is settled before examining copy affordance");
                    clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                    if (i < 2)
                    {
                        var action = CopyAction() ?? throw new InvalidOperationException("Missing canonical mounted copy link.");
                        Require(ReferenceEquals(action.DataContext, rows[i]) &&
                            ToolTip.GetTip(action) as string == "Copy link",
                            "copy link affordance owns the exact selected row and has a user-facing tooltip");
                        Press(action);
                        WaitFor(() => ReadClipboard() == urls[i], "physical copy returns exact original observed HTTPS URL including case");
                    }
                    else
                    {
                        Require(CopyAction() is not { IsEffectivelyEnabled: true },
                            "malformed or foreign original cannot expose an enabled copy link");
                        Pump(100);
                        Require(ReadClipboard() == sentinel, "invalid row leaves isolated clipboard unchanged");
                    }
                    Require(Immutable(), "copy/selection do not read again, launch, create a turn, alter draft/queue/link, or change checkout");
                }
                Select(rows[0]);
                WaitFor(() => ExistingHeader(rows[0]) is { Bounds.Width: > 0 }, "return to canonical first peer");
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                Press(CopyAction() ?? throw new InvalidOperationException("Missing reopened canonical copy link."));
                WaitFor(() => ReadClipboard() == urls[0], "returning peer copies only its own exact URL");
                Require(Immutable(), "all actual clipboard interactions stay local and existing observations unchanged");
                Console.WriteLine("native PR copy link accepted: physical owned canonical copy and peer switching preserve original URLs, malformed/foreign refusal, no launcher/read/turn/draft/queue/link effect");

                Button? CopyAction() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.IsAttachedToVisualTree() && b.IsEffectivelyVisible && b.Name == "CopyVerifiedPullRequestLink");
                Button? ExistingHeader(PullRequestItemViewModel row) => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                    b.IsAttachedToVisualTree() && b.IsEffectivelyVisible && ReferenceEquals(b.DataContext, row) &&
                    ReferenceEquals(b.Command, vm.OpenPullRequestExternalCommand) && Equals(b.CommandParameter, row.Url));
                bool Immutable() => vm.ActiveThread?.ThreadId == thread.ThreadId && Volatile.Read(ref reads) == readCount &&
                    Volatile.Read(ref launches) == 0 && !File.Exists(launcherLog) && observer.ReadComposerDraft(thread.ThreadId) == "Keep local unsent draft." &&
                    observer.GetThread(thread.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0 &&
                    urls.All(url => observer.FindLocalPullRequestThreadIds(url, project).Count == 0) &&
                    !Directory.EnumerateFileSystemEntries(checkout).Any() &&
                    rows.All(row => vm.InspectorRecentPullRequests.Any(r => ReferenceEquals(r, row))) &&
                    rows.Select(r => r.Url).SequenceEqual(urls);
                void Select(PullRequestItemViewModel value)
                {
                    if (ReferenceEquals(vm.SelectedPullRequest, value)) return;
                    if (vm.SelectedPullRequest is not null)
                    {
                        Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                            ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)));
                        WaitFor(() => vm.SelectedPullRequest is null && vm.IsPullRequestListVisible, "actual physical Back restores list");
                    }
                    Button? row = null;
                    WaitFor(() => (row = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.SelectPullRequestCommand) && ReferenceEquals(b.CommandParameter,value))) is not null,
                        "actual native list contains exact selected PR target");
                    Press(row!);
                    WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, value), "physical click selects exact PR row");
                }
                void Press(Control target)
                {
                    target.BringIntoView();
                    Point point = default;
                    WaitFor(() => target.IsEffectivelyVisible && target.IsEffectivelyEnabled && target.IsArrangeValid &&
                        target.Bounds.Width > 0 && target.Bounds.Height > 0 &&
                        window.InputHitTest(point = Center(target, window)) is Visual hit &&
                        (hit == target || target.IsVisualAncestorOf(hit)), "physical native pointer targets exact mounted control");
                    window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(100);
                }
            }
            finally
            {
                ChatBrowserLink.SetLauncher(window, null);
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
            Environment.SetEnvironmentVariable("LIBERCODE_FIXTURE_PR_LAUNCH", originalMarker);
            setLanguage.Invoke(null, [previousLanguage]); root.Delete(recursive: true);
        }
    }
}
