using System.Net;
using System.Reflection;
using Avalonia.Threading;
using LiberCode.Core.Persistence;
using LiberCode.Core.Updates;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void NativeBackgroundUpdateFlag()
    {
        // T3 FeatureFlags.test.ts:7 is a server list parser. Desktop has
        // an independent existing opt-out for an automatic local action.
        const string disableVariable = "LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES";
        const string upstreamVariable = "T3CODE_FEATURE_FLAGS";
        var previousDisable = Environment.GetEnvironmentVariable(disableVariable);
        var previousUpstream = Environment.GetEnvironmentVariable(upstreamVariable);
        var directory = Directory.CreateTempSubdirectory("libercode-native-update-flag-");
        try
        {
            var updateConstructor = typeof(UpdateService).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, null,
                [typeof(HttpMessageHandler), typeof(string)], null)!;
            var workspaceConstructor = typeof(MainWindowViewModel).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
                .Single(constructor => constructor.GetParameters().Length == 6);
            var start = typeof(MainWindowViewModel).GetMethod("StartBackgroundUpdater", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var dispose = typeof(MainWindowViewModel).GetMethod("DisposeUpdater", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var close = typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var timerField = typeof(MainWindowViewModel).GetField("_updateTimer", BindingFlags.NonPublic | BindingFlags.Instance)!;
            (string? Disable, string? Upstream)[] cases =
            [
                (null, null),
                (null, " tanstack_source , secret_providers=1 "),
                (null, "tanstack_source=0,github_app_client_id=Iv23=x"),
                (null, "tanstack_source,typo_flag"),
                (null, "tanstack_source,secret_providers=maybe"),
                ("0", null),
                (" 1 ", null),
                ("maybe", null),
                ("1", "tanstack_source,secret_providers=maybe")
            ];
            for (var index = 0; index < cases.Length; index++)
            {
                var (disable, upstream) = cases[index];
                Environment.SetEnvironmentVariable(disableVariable, disable);
                Environment.SetEnvironmentVariable(upstreamVariable, upstream);
                using var database = new SqliteOrchestrationEngine(Path.Combine(directory.FullName, $"fixture-{index}.db"));
                using var handler = new NativeUpdateFlagFixture();
                using var service = (UpdateService)updateConstructor.Invoke([handler, "fixture/offline"]);
                var workspace = (MainWindowViewModel)workspaceConstructor.Invoke([database, false, null, service, directory.FullName, false]);
                try
                {
                    start.Invoke(workspace, []);
                    var timer = (DispatcherTimer?)timerField.GetValue(workspace);
                    Require(disable == "1" ? timer is null : timer is { IsEnabled: true },
                        $"case {index}: only the exact native opt-out prevents scheduling");
                    Require(handler.Requests == 0, "configuring the background timer does not contact a release service");
                    if (disable == "1")
                    {
                        var manual = workspace.CheckForUpdateCommand.ExecuteAsync(null);
                        WaitFor(() => manual.IsCompleted, "manual update check is available even with automatic updates disabled");
                        manual.GetAwaiter().GetResult();
                        Require(handler.Requests == 1 && timerField.GetValue(workspace) is null,
                            "only the explicit manual check contacts the injected offline responder; the timer remains absent");
                    }
                }
                finally
                {
                    dispose.Invoke(workspace, []);
                    close.Invoke(workspace, []);
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(disableVariable, previousDisable);
            Environment.SetEnvironmentVariable(upstreamVariable, previousUpstream);
            directory.Delete(recursive: true);
        }
        Console.WriteLine("Native feature boundary: exact updater opt-out, unrelated T3 lists ignored, manual offline check remains available.");
    }

    private sealed class NativeUpdateFlagFixture : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        }
    }
}
