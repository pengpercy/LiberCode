using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ProviderMuseProtocolTests : IDisposable
{
    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("libercode-t3-muse-");

    // T3 15a3ce8 packages/provider-muse/src/server/protocol.test.ts:
    // "keeps denied and abort separate when Muse offers both"
    [Fact]
    public async Task KeepsNativeDeclineAndAbortDistinctAndSendsDeclineFromTheActualRouter()
    {
        using var body = JsonDocument.Parse("""
            {"availableChoices":[{"choiceId":"deny","label":"Deny","decision":"denied","scope":"once"},
            {"choiceId":"abort","label":"Stop","decision":"abort","scope":"once"}]}
            """);
        var choices = ProviderSetup.MuseApprovalChoices(body.RootElement);
        Assert.Equal("deny", choices.Resolve(ProviderApprovalDecision.Deny));
        Assert.Equal("abort", choices.Resolve(ProviderApprovalDecision.Cancelled));
        if (OperatingSystem.IsWindows()) return;
        var frames = await ExecuteAsync(approve: false);
        Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.ApprovalRequired);
        Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.ApprovalResolved);
        Assert.Equal("deny", await File.ReadAllTextAsync(Path.Combine(_home.FullName, "fixture-choice")));
    }

    // T3 15a3ce8 packages/provider-muse/src/server/itemPresentation.test.ts:
    // "preserves an edit's file and exact old/new text for the shared diff UI"
    // "preserves write content and provider-supplied patches"
    // "does not report native %s activity as successful" (rejected)
    [Fact]
    public async Task NativeEditWritePatchAndRejectedEventsAreProjectedThroughTheRealRouter()
    {
        if (OperatingSystem.IsWindows()) return;
        var frames = await ExecuteAsync(approve: true);
        Assert.Single(frames, frame => frame.Kind == ProviderStreamEventKind.Completed);
        Assert.Equal("allow", await File.ReadAllTextAsync(Path.Combine(_home.FullName, "fixture-choice")));
        var actions = frames.Where(frame => frame.Kind == ProviderStreamEventKind.ToolCallCompleted).ToArray();
        Assert.Equal(["edit", "write", "patch", "rejected"], actions.Select(frame => frame.ActivityId));
        Assert.Equal(ActivityKind.FileEdit, actions[0].Activity);
        Assert.Equal(new ProviderNativeFileChange("src/index.ts", "old\n", "", null), actions[0].NativeFileChange);
        Assert.Equal(["src/index.ts"], actions[0].ChangedFiles);
        Assert.Equal(new ProviderNativeFileChange("README.md", null, "Hello\n", null), actions[1].NativeFileChange);
        Assert.Equal(new ProviderNativeFileChange("README.md", null, null, "@@ -1 +1 @@\n-old\n+new"), actions[2].NativeFileChange);
        Assert.Equal("@@ -1 +1 @@\n-old\n+new", actions[2].Detail);
        Assert.Equal("Muse reported rejected.\nNative explanation", actions[3].Detail);
        Assert.True(actions[3].ToolFailed);
        Assert.False(actions[0].ToolFailed);
    }

    // T3 15a3ce8 packages/provider-muse/src/server/modelCatalog.test.ts:
    // "normalizes saved and implicit efforts against the selected model before dispatch"
    [Theory]
    [InlineData("missing", "", "high")]
    [InlineData("missing", "max", "max")]
    [InlineData("missing", "ultra", "high")]
    [InlineData("[\"xhigh\"]", "", "xhigh")]
    [InlineData("[\"xhigh\"]", "low", "xhigh")]
    [InlineData("[]", "max", null)]
    [InlineData("no-catalog", "max", "max")]
    public async Task ResolvesEffortOfTheSelectedNativeModelBeforeTheWireTurn(string variants, string saved, string? expected)
    {
        if (OperatingSystem.IsWindows()) return;
        var nativeCatalog = variants is "no-catalog" or "missing" ? "" : ",\"variants\":" + variants;
        using var listing = JsonDocument.Parse("""
            {"providerId":"meta","models":[{"modelId":"muse-default","displayLabel":"Fixture","providerId":"meta","isDefault":true
            """ + nativeCatalog + "}]}");
        var models = variants == "no-catalog" ? [] : ProviderSetup.ParseMuseModelCatalog(listing.RootElement)!;
        var events = await ExecuteAsync(true, models, saved);
        Assert.Contains(events, frame => frame.Kind == ProviderStreamEventKind.Completed);
        var captured = await File.ReadAllTextAsync(Path.Combine(_home.FullName, "fixture-effort"));
        Assert.Equal(expected ?? "<omitted>", captured);
    }

    private async Task<IReadOnlyList<ProviderStreamEvent>> ExecuteAsync(bool approve, IReadOnlyList<ModelDescriptor>? models = null, string saved = "high")
    {
        var script = Path.Combine(_home.FullName, "fake-muse");
        await ExecutableFixture.WriteAsync(script, """
            #!/usr/bin/env python3
            import json, sys
            from pathlib import Path
            def emit(**values):
                print(json.dumps({"jsonrpc":"2.0", **values}), flush=True)
            def item(item_id, tool, command, status="completed", **extras):
                return {"itemId":item_id,"kind":"toolCall","turnId":turn,"tool":tool,
                        "args":json.dumps(command),"status":status,"revision":1,**extras}
            for raw in sys.stdin:
                request=json.loads(raw)
                method=request["method"]
                req=request.get("id")
                data=request.get("params",{})
                if method=="initialize":
                    emit(id=req,result={})
                elif method=="session/start":
                    session=data["sessionId"]
                    emit(id=req,result={"session":{"sessionId":session}})
                elif method=="turn/start":
                    turn=data["commandId"]
                    Path("fixture-effort").write_text(data.get("reasoningEffort","<omitted>"))
                    emit(id=req,result={"turnId":turn})
                    base={"sessionId":session,"turnId":turn}
                    emit(method="approval/requested",params={**base,"approvalId":"approval-fixture",
                         "currentRequirementId":{"approvalId":"approval-fixture"},"toolName":"fixture-tool",
                         "availableChoices":[{"choiceId":"allow","decision":"approved","scope":"once"},
                                             {"choiceId":"deny","decision":"denied","scope":"once"},
                                             {"choiceId":"abort","decision":"abort","scope":"once"}]})
                elif method=="approval/decide":
                    Path("fixture-choice").write_text(data["choiceId"])
                    emit(id=req,result={})
                    base={"sessionId":session,"turnId":turn}
                    for entry in [
                       item("edit","edit_file",{"file_path":"src/index.ts","old_string":"old\n","new_string":""}),
                       item("write","write_file",{"path":"README.md","content":"Hello\n"}),
                       item("patch","apply_patch",{"path":"README.md","patch":"@@ -1 +1 @@\n-old\n+new"}),
                       item("rejected","search_files",{},"rejected",fallbackText="Native explanation"),
                       {**item("foreign","write_file",{"path":"invalid"}),"turnId":"unrelated"}]:
                        emit(method="item/completed",params={**base,"item":entry})
                    emit(method="turn/completed",params={**base,"terminal":"completed"})
                    break
            """);
        using var router = new ProviderRouter();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var setup = new ProviderSetup(Path.Combine(_home.FullName, "app"));
        var instance = new ProviderInstanceInfo("fixture-muse", ProviderDriverKind.Muse, "Muse", "", true, true,
            models ?? [], new(BinaryPath: script));
        var launch = setup.CreateLaunch(instance, "")! with
        {
            Environment = new Dictionary<string, string>
            {
                ["XDG_CONFIG_HOME"] = _home.CreateSubdirectory("config").FullName,
                ["MUSE_AUTH_PATH"] = ""
            }
        };
        var request = new ProviderTurnRequest(_home.FullName, "Synthetic fixture",
            new("fixture-muse", ProviderDriverKind.Muse, "muse-default", saved),
            RuntimeMode.ApprovalRequired, InteractionMode.Default, launch);
        var events = new List<ProviderStreamEvent>();
        await foreach (var frame in router.Resolve(ProviderDriverKind.Muse)!.ExecuteTurnAsync(request, timeout.Token))
        {
            events.Add(frame);
            if (frame.Kind == ProviderStreamEventKind.ApprovalRequired)
                Assert.True(frame.Approval!.TryDecide(approve ? ProviderApprovalDecision.AllowOnce : ProviderApprovalDecision.Deny));
        }
        return events;
    }

    public void Dispose() => _home.Delete(recursive: true);
}
