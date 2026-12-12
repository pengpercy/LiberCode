namespace LiberCode.TestFixtures;

internal static class ClaudeChecklistWireFixture
{
    internal const string Session = "70cd36ea-804c-4d12-aaa1-cee2312067e8";

    internal static void Write(string binary)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
    File.WriteAllText(binary, """
        #!/usr/bin/python3
        import json, os, pathlib, sys, time
        args = sys.argv[1:]
        if '--version' in args:
            print('2.1.81 (fixture)', flush=True)
            raise SystemExit(0)
        root = pathlib.Path.cwd()
        profile = pathlib.Path(os.environ['CLAUDE_CONFIG_DIR'])
        assert profile == root / 'profile'
        session = '70cd36ea-804c-4d12-aaa1-cee2312067e8'
        tasks = profile / 'tasks' / session
        cont = '--resume' in args
        if cont: assert args[args.index('--resume') + 1] == session
        def emit(kind, **kwargs):
            print(json.dumps(dict(type=kind, session_id=session, **kwargs)), flush=True)
        def tool(ident, name, inputs, result):
            emit('assistant', message={'content':[{'type':'tool_use','id':ident,'name':name,'input':inputs}]})
            emit('user', message={'content':[{'type':'tool_result','tool_use_id':ident,'content':'Done.'}]}, tool_use_result=result)
        def save(task_id, label, status):
            (tasks / (task_id + '.json')).write_text(json.dumps(dict(id=task_id,subject=label,status=status,description='',blocks=[],blockedBy=[])))
        for line in sys.stdin:
            msg = json.loads(line)
            request = msg.get('request_id')
            if request == 'composer':
                emit('control_response', response={'subtype':'success','request_id':request,'response':{'commands':[]}})
                raise SystemExit(0)
            if request == 'libercode-initialize':
                emit('system',subtype='init')
                emit('control_response',response={'subtype':'success','request_id':request,'response':{}})
                continue
            if request == 'libercode-model-settings':
                emit('control_response',response={'subtype':'success','request_id':request,'response':{}})
                continue
            assert msg['type'] == 'user'
            with (root / 'wire.ndjson').open('a') as wire:
                wire.write(json.dumps(dict(resume=session if cont else None, content=msg['message']['content']))+'\n')
            if not cont:
                tasks.mkdir(parents=True)
                save('1','Inspect','pending')
                tool('create1','TaskCreate',{'subject':'Inspect'},{'task':{'id':'1','subject':'Inspect'}})
                save('2','Implement','pending')
                tool('create2','TaskCreate',{'subject':'Implement'},{'task':{'id':'2','subject':'Implement'}})
                save('1','Inspect','in_progress')
                tool('change1','TaskUpdate',{'taskId':'1','status':'in_progress'},{'success':True,'taskId':'1'})
            else:
                assert json.loads((tasks / '1.json').read_text())['status'] == 'in_progress'
                assert json.loads((tasks / '2.json').read_text())['status'] == 'pending'
                save('1','Inspected','completed')
                tool('change2','TaskUpdate',{'taskId':'1','subject':'Inspected','status':'completed'},{'success':True,'taskId':'1'})
                since = time.monotonic()
                while not (root/'release-second').exists() and time.monotonic() - since < 20: time.sleep(.03)
                assert (root/'release-second').exists()
            emit('result',subtype='success',is_error=False,result='Fixture reply')
            raise SystemExit(0)
        """.ReplaceLineEndings("\n") + "\n");
    File.SetUnixFileMode(binary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
