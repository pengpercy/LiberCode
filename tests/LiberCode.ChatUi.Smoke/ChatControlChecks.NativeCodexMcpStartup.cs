using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCodexMcpStartup()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/false")) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-codex-mcp-startup";
        var folder = Directory.CreateTempSubdirectory("libercode-codex-mcp-status-");
        try
        {
            var path = Path.Combine(folder.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            var selection = new ModelSelection(project, ProviderDriverKind.Codex, "fixture-model", "");
            store.WriteSetting("project.location:" + project, folder.FullName);
            var thread = store.CreateThread(project, "Fixture", "MCP status fixture", selection);
            var vm = new MainWindowViewModel(store);
            var ownerType = typeof(MainWindowViewModel);
            var router = (ProviderRouter)ownerType.GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            var driver = new NativeCodexMcpStartupFixture();
            drivers[driver.Kind] = driver;
            ownerType.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new ProviderInstanceInfo[]
            {
                new(selection.InstanceId, driver.Kind, "Inert Codex MCP fixture", "", true, true,
                    [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: folder.FullName))
            });
            vm.ActiveThread = null;
            vm.ActiveThread = thread;
            var composer = new Composer { DataContext = vm };
            var timeline = new MessagesTimeline { DataContext = vm };
            var surface = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            Grid.SetRow(composer, 1);
            surface.Children.Add(timeline);
            surface.Children.Add(composer);
            var window = new Window { Content = surface, Width = 1080, Height = 820 };
            try
            {
                window.Show(); Pump(155);
                vm.ComposerText = "use example_mcp";
                Pump(70);
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                Require(send.IsEffectivelyVisible && send.IsEffectivelyEnabled, "real Codex Composer can send the inert user turn");
                Click(window, send);
                for (var steps = 0; steps < 260 && (vm.IsActiveThreadRunning || store.GetThread(thread.ThreadId)!.Turns.Count != 1); steps++)
                    Pump(20);
                Require(driver.Starts == 1 && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                    $"the real Composer settles its inert Codex fixture once (starts={driver.Starts}, " +
                    $"running={vm.IsActiveThreadRunning}, feedback={vm.AttachmentFeedback}, draft={vm.ComposerText})");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                var turn = reopened.GetThread(thread.ThreadId)!.Turns.Single();
                Require(turn.Execution?.Status == ThreadStatus.Completed && driver.Starts == 1,
                    "MCP startup warnings do not interrupt the actual Codex turn");
                var notices = turn.Activities.Where(activity => HasServer(activity.Title, "example_mcp") ||
                    HasServer(activity.Title, "login_mcp")).ToArray();
                Require(notices.Length == 2 && HasServer(notices[0].Title, "example_mcp") && notices[0].Detail == "" &&
                    HasServer(notices[1].Title, "login_mcp") && IsSignIn(notices[1].Detail) &&
                    reopened.ReadComposerQueue().Count == 0 &&
                    !turn.Activities.Any(activity => activity.Detail.Contains("UNTRUSTED-FIXTURE", StringComparison.Ordinal)),
                    "settled Codex timeline stores exactly the scoped MCP names and only the named sign-in requirement");
                if (!vm.ActiveTurns.Single().ShowWorkDetails)
                    Click(window, VisibleWorkHeader(timeline), settleMs: 330);
                for (var spins = 0; spins < 240 && StartupGroup() is null && !Labels().Any(text => HasServer(text, "login_mcp")); spins++)
                    Pump(20);
                if (StartupGroup() is { } groupButton && groupButton.DataContext is TurnActivityGroupViewModel { IsExpanded: false })
                {
                    groupButton.BringIntoView();
                    Pump(50);
                    Click(window, groupButton, settleMs: 250);
                }
                for (var spins = 0; spins < 240 && !Labels().Any(text => HasServer(text, "login_mcp")); spins++) Pump(20);
                var labels = Labels();

                string[] Labels() => timeline.GetVisualDescendants().OfType<TextBlock>().Where(block => block.IsEffectivelyVisible)
                    .Select(block => block.Text ?? "").ToArray();
                Button? StartupGroup() => timeline.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader") &&
                    button.DataContext is TurnActivityGroupViewModel group && group.Entries.Any(entry => HasServer(entry.RowLabel, "login_mcp")));
                Require(labels.Any(text => HasServer(text, "example_mcp")) && labels.Any(text => HasServer(text, "login_mcp")) &&
                    !labels.Any(text => text.Contains("UNTRUSTED-FIXTURE", StringComparison.Ordinal)),
                    "real timeline renders both startup notices without untrusted instructions");
                var loginRow = timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("workRow") &&
                    HasServer(AutomationProperties.GetName(button) ?? "", "login_mcp"));
                Require(!timeline.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                    button.Classes.Contains("workRow") && HasServer(AutomationProperties.GetName(button) ?? "", "example_mcp")),
                    "the ordinary startup warning does not offer a sign-in disclosure");
                var activity = loginRow.GetVisualAncestors().OfType<StackPanel>().First(panel => panel.Classes.Contains("workCitationTarget"));
                loginRow.BringIntoView(); Pump(50); Click(window, loginRow, settleMs: 310);
                Require(activity.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                    body.IsEffectivelyVisible && IsSignIn(body.SourceText ?? "") &&
                    body.GetVisualDescendants().OfType<FindTextBlock>().Any(block => block.IsEffectivelyVisible &&
                        IsSignIn(block.Inlines is { Count: > 0 } inlines
                            ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? ""))) &&
                    !timeline.GetVisualDescendants().OfType<MarkdownBody>().Any(body => body.IsEffectivelyVisible &&
                        body.SourceText?.Contains("UNTRUSTED-FIXTURE", StringComparison.Ordinal) == true),
                    "the actual named work notice expands to the rendered sign-in requirement without raw provider instructions");
            }
            finally
            {
                window.Close();
                ownerType.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { folder.Delete(recursive: true); }

        static bool HasServer(string title, string server) =>
            title == $"MCP 服务 {server} 启动失败" || title == $"MCP server {server} failed to start";
        static bool IsSignIn(string text) => text is "此 MCP 服务需要登录。" or "Sign-in required for this MCP server.";
    }

    private sealed class NativeCodexMcpStartupFixture : IStreamingProviderDriver
    {
        private int _starts;
        internal int Starts => Volatile.Read(ref _starts);
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Inert Codex MCP status";
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The inert fixture must not probe a vendor.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _starts);
            yield return new(ProviderStreamEventKind.SessionIdentity, "codex-mcp-status-fixture", NativeTurnId: "codex-mcp-turn-fixture");
            yield return new(ProviderStreamEventKind.PermissionNotice, "UNTRUSTED-FIXTURE")
                { CodexMcpStartup = new("example_mcp", false) };
            yield return new(ProviderStreamEventKind.PermissionNotice, "UNTRUSTED-FIXTURE")
                { CodexMcpStartup = new("login_mcp", true) };
            yield return new(ProviderStreamEventKind.TextDelta, "The original Codex turn finished.");
            await Task.Delay(40, cancellationToken);
            yield return new(ProviderStreamEventKind.Completed, "The original Codex turn finished.");
        }
    }
}
