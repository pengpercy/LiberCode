using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCodexFileApprovalOrder()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/python3"))
            throw new PlatformNotSupportedException("Requires the opt-in Python stdio fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-codex-file-approval-order-");
        var profile = root.CreateSubdirectory("profile");
        var replies = Path.Combine(profile.FullName, "file-approval-replies.ndjson");
        var witness = Path.Combine(root.FullName, "untouched.txt");
        File.WriteAllText(witness, "original local bytes");
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var binary = Path.Combine(root.FullName, "codex-file-approval-fixture");
            File.WriteAllText(binary, """
                #!/usr/bin/python3
                import json, sys
                from pathlib import Path
                home = Path(__file__).parent / 'profile'
                tid, turn = 'fixture-file-approval-thread', 'fixture-file-approval-turn'
                phase = None
                a = [dict(path='/w/c.ts', kind=dict(type='update', move_path='/w/d.ts'), diff=''),
                     dict(path='/w/e.ts', kind=dict(type='delete'), diff=''),
                     dict(path='/w/a.ts', kind=dict(type='add'), diff='')]
                b = [dict(path='/w/b.ts', kind=dict(type='update'), diff='')]
                def emit(event):
                    print(json.dumps(event,separators=(',',':')),flush=True)
                def notify(method, **args):
                    emit(dict(method=method,params=dict(threadId=tid,**args)))
                def item(when, ident, changes):
                    notify('item/'+when,turnId=turn,item=dict(type='fileChange',id=ident,changes=changes,status='inProgress' if when=='started' else 'completed'))
                def approve(ident, request):
                    emit(dict(id=request,method='item/fileChange/requestApproval',params=dict(threadId=tid,turnId=turn,itemId=ident)))
                def reply(seq, **result):
                    emit(dict(id=seq,result=result))
                for line in sys.stdin:
                    frame = json.loads(line)
                    method, seq = frame.get('method'), frame.get('id')
                    if method == 'initialize': reply(seq,userAgent='fixture/0.155.0')
                    elif method == 'skills/list' or method == 'model/list': reply(seq,data=[])
                    elif method == 'account/read': reply(seq,account={'type':'chatgpt'})
                    elif method == 'thread/start': reply(seq,thread={'id':tid})
                    elif method == 'turn/start':
                        assert phase is None
                        reply(seq,turn={'id':turn,'status':'inProgress','startedAt':1700000000})
                        notify('turn/started',turn={'id':turn,'status':'inProgress'})
                        item('started','patch-a',a)
                        item('started','patch-b',b)
                        phase = 0
                        approve('patch-b',0)
                    elif method is None and seq in (0,1) and isinstance(frame.get('result'),dict):
                        assert type(seq) is int and seq == phase
                        with (home/'file-approval-replies.ndjson').open('a') as out:
                            out.write(json.dumps(frame)+'\n')
                        if phase == 0:
                            item('completed','patch-b',b)
                            phase = 1
                            approve('patch-a',1)
                        else:
                            item('completed','patch-a',a)
                            phase = 2
                            notify('turn/completed',turn={'id':turn,'status':'completed'})
                            # The fake records decisions only; it never applies any file operation.
                """.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "workspace.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var selection = new ModelSelection("fixture-codex-file-approval", ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline Codex", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: binary, HomePath: profile.FullName));
            store.WriteSetting("providers.configured",
                JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider }, LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting("project.location:file-approval-fixture", root.FullName);
            var thread = store.CreateThread("file-approval-fixture", "Fixture", "Reverse file approvals", selection, RuntimeMode.ApprovalRequired);
            vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            vm.ActiveThread = null;
            vm.ActiveThread = vm.Threads.Single(t => t.ThreadId == thread.ThreadId);
            var composer = new Composer { DataContext = vm };
            window = new Window { Width = 1050, Height = 720, Content = composer };
            window.Show();
            vm.ComposerText = "Exercise two inert file approval descriptions";
            Pump(160);
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            Require(send.IsEffectivelyVisible && send.IsEffectivelyEnabled, "the real native Composer can send the exact fixture prompt");
            Click(window, send);
            Await(() => Card() is not null, "the first real provider approval is presented");
            var first = Card()!;
            var firstOwner = first.DataContext;
            var firstAction = Action(first);
            Require(Heading(first), "the first real approval is labeled as a Codex file change");
            Click(window, Decision(first, "deny"));
            Await(() => ReadReplies().Length == 1, "the first actual native button produces one recorded response");
            Await(() => Card() is { } current && !ReferenceEquals(firstOwner, current.DataContext), "the second real provider approval is presented");
            var second = Card()!;
            var secondAction = Action(second);
            Require(Heading(second), "the second real approval is labeled as a Codex file change");
            Click(window, Decision(second, "allow"));
            Await(() => !vm.IsActiveThreadRunning && !vm.IsActiveThreadSettling && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                "both actual approval decisions settle the single native conversation turn");
            var recorded = ReadReplies();
            Require(recorded.Length == 2 && recorded[0].GetProperty("id").GetInt32() == 0 && recorded[1].GetProperty("id").GetInt32() == 1 &&
                recorded[0].GetProperty("result").GetProperty("decision").GetString() == "decline" &&
                recorded[1].GetProperty("result").GetProperty("decision").GetString() == "accept" &&
                store.GetThread(thread.ThreadId)!.Turns.Single().Execution?.Status == ThreadStatus.Completed &&
                File.ReadAllText(witness) == "original local bytes",
                "only one actual response per original numeric RPC ID, with no local file mutation");
            Require(firstAction == "update /w/b.ts" && secondAction == "add /w/a.ts\nupdate /w/c.ts -> /w/d.ts\ndelete /w/e.ts",
                $"each actual out-of-order native approval displays only its own exact operation and path (first: {firstAction}; second: {secondAction})");

            ApprovalCard? Card() => composer.GetVisualDescendants().OfType<ApprovalCard>()
                .SingleOrDefault(x => x.IsEffectivelyVisible && x.DataContext is PendingPreviewAction);
            static string? Action(ApprovalCard card) =>
                card.GetVisualDescendants().OfType<SelectableTextBlock>().Single(x => x.IsEffectivelyVisible).Text;
            static bool Heading(ApprovalCard card) =>
                card.GetVisualDescendants().OfType<TextBlock>().Any(x => x.IsEffectivelyVisible && x.Text == "Codex · File change");
            static Button Decision(ApprovalCard card, string parameter) => card.GetVisualDescendants().OfType<Button>()
                .Single(x => x.IsEffectivelyVisible && x.IsEffectivelyEnabled && x.Classes.Contains("approval-action") && Equals(x.CommandParameter, parameter));
            JsonElement[] ReadReplies() => !File.Exists(replies) ? [] : File.ReadLines(replies).Where(line => line.EndsWith('}'))
                .Select(line => { using var doc = JsonDocument.Parse(line); return doc.RootElement.Clone(); }).ToArray();
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            root.Delete(recursive: true);
        }

        static void Await(Func<bool> condition, string marker)
        {
            for (var elapsed = 0; elapsed < 9000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), marker);
        }
    }
}
