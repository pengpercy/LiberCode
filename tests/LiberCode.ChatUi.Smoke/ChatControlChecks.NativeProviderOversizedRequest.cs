using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProviderOversizedRequest()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("Requires the inert local ACP stdio fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string authored = "Use the inert oversized request response";
        const string discarded = "discarded-gateway-page-fixture";
        var root = Directory.CreateTempSubdirectory("libercode-provider-413-");
        string At(string file) => Path.Combine(root.FullName, file);
        MainWindowViewModel? workspace = null;
        Window? owner = null;
        try
        {
            var binary = At("inert-acp");
            File.WriteAllText(binary, """
                #!/usr/bin/python3
                import json, sys
                from pathlib import Path
                def emit(identifier, **fields):
                    print(json.dumps(dict(jsonrpc="2.0", id=identifier, **fields)),flush=True)
                for line in sys.stdin:
                    frame=json.loads(line)
                    method, rpc=frame.get("method"),frame.get("id")
                    params=frame.get("params",{})
                    if method=="initialize":
                        assert params["protocolVersion"]==1
                        emit(rpc,result={"protocolVersion":1,"agentCapabilities":{}})
                    elif method=="session/new":
                        emit(rpc,result={"sessionId":"inert-oversized"})
                    elif method=="session/prompt":
                        assert params["sessionId"]=="inert-oversized"
                        text=[p["text"] for p in params["prompt"] if p.get("type")=="text"]
                        assert text==["Use the inert oversized request response"]
                        with (Path(__file__).parent/"wire").open("a") as witness: witness.write(text[0]+"\n")
                        emit(rpc,error={"code":-32000,"message":"413 <html><title>413 Request Entity Too Large</title><body>discarded-gateway-page-fixture</body></html>"})
                    elif rpc is not None:
                        emit(rpc,result={})
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var database = At("fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var selection = new ModelSelection("fixture-oversized-acp", ProviderDriverKind.AcpRegistry, "default", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Inert ACP", "", true, true,
                [new(selection.ModelId, "Fixture", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: binary, HomePath: root.FullName, AcpV2Preview: false));
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            const string project = "provider-oversized-fixture";
            store.WriteSetting("project.location:" + project, root.FullName);
            var thread = store.CreateThread(project, "Fixture", "Oversized request", selection, RuntimeMode.FullAccess);
            var current = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(current.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(current.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(current, new[] { provider });
            current.ActiveThread = null;
            current.ActiveThread = current.Threads.Single(item => item.ThreadId == thread.ThreadId);
            var composer = new Composer { DataContext = current };
            var timeline = new MessagesTimeline { DataContext = current };
            var layout = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
            layout.Children.Add(timeline);
            Grid.SetRow(composer, 1);
            layout.Children.Add(composer);
            owner = new Window { Width = 1050, Height = 880, Content = layout };
            owner.Show();
            Pump(160);
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            composer.FindControl<TextBox>("MessageInput")!.Focus();
            owner.KeyTextInput(authored);
            Wait(() => current.ComposerText == authored && send.IsEffectivelyVisible && send.IsEffectivelyEnabled,
                "the actual Composer accepts the inert request");
            Click(owner, send);
            Wait(() => File.Exists(At("wire")) && !current.IsActiveThreadRunning && !current.IsActiveThreadSettling &&
                observer.GetThread(thread.ThreadId)?.Turns is [{ Execution.Status: ThreadStatus.Failed }],
                "one actual inert transport request fails and the failed turn settles");
            Wait(() => timeline.GetVisualDescendants().OfType<TextBlock>()
                .Any(control => control.IsEffectivelyVisible && IsOversizedGuidance(control.Text)),
                "the failed native turn shows specific HTTP 413 guidance instead of a generic provider failure");
            Pump(250);
            Require(File.ReadAllLines(At("wire")).SequenceEqual([authored]) && observer.ReadComposerQueue().Count == 0,
                "the failed request is not dispatched again");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var turn = reopened.GetThread(thread.ThreadId)!.Turns.Single();
            Require(turn.UserMessage == authored && !turn.AssistantMarkdown.Contains(discarded, StringComparison.Ordinal) &&
                new ChatTurnViewModel(turn).TimelineNotices.Any(notice => IsOversizedGuidance(notice.Detail)) &&
                !timeline.GetVisualDescendants().OfType<TextBlock>().Any(control => control.Text?.Contains(discarded, StringComparison.Ordinal) == true),
                "reopening keeps the useful reason without persisting or displaying the raw gateway page");
        }
        finally
        {
            owner?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            root.Delete(recursive: true);
        }

        static bool IsOversizedGuidance(string? text) => text is not null && text.Contains("HTTP 413", StringComparison.Ordinal) &&
            text.Contains("/clear", StringComparison.Ordinal);

        static void Wait(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 450 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }
}
