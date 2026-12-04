using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public class AcpPreviewPermissionModelTests
{
    [Theory]
    [InlineData("allow", "selected", "once")]
    [InlineData("deny", "selected", "reject")]
    [InlineData("cancel", "cancelled", null)]
    [InlineData("foreign", "cancelled", null)]
    [InlineData("different-model", null, null)]
    public async Task PreviewVerifiesNamedModelAndHonorsOnlyRecognizedOncePermissions(
        string scenario, string? expectedOutcome, string? expectedOption)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-acp-preview-grants-");
        try
        {
            var agent = Path.Combine(root.FullName, "agent");
            await File.WriteAllTextAsync(agent, """
                #!/bin/sh
                scenario=__SCENARIO__
                focused=fixture-session
                if [ "$scenario" = foreign ]; then focused=other-session; fi
                read_line() { IFS= read -r record || exit 2; printf '%s\n' "$record" > "$1"; }
                config() {
                  printf '%s' '{"configId":"active-model","type":"select","category":"model","currentValue":"' "$1" '","options":[{"value":"first","name":"First"},{"value":"target","name":"Target"}]}'
                }
                read_line init
                printf '%s\n' '{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":2,"info":{"name":"fixture","version":"1"},"capabilities":{"session":{}}}}'
                read_line session
                printf '%s%s%s\n' '{"jsonrpc":"2.0","id":2,"result":{"sessionId":"fixture-session","configOptions":[' "$(config first)" ']}}'
                read_line model
                if [ "$scenario" = different-model ]; then
                  printf '%s%s%s\n' '{"jsonrpc":"2.0","id":4,"result":{"configOptions":[' "$(config first)" ']}}'
                  read_line unexpected
                  exit 0
                fi
                printf '%s%s%s\n' '{"jsonrpc":"2.0","id":4,"result":{"configOptions":[' "$(config target)" ']}}'
                read_line prompt
                printf '%s\n' '{"jsonrpc":"2.0","id":3,"result":{"messageId":"user"}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"user_message","messageId":"user","content":[]}}}'
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"state_update","state":"running"}}}'
                printf '%s%s%s\n' '{"jsonrpc":"2.0","id":99,"method":"session/request_permission","params":{"sessionId":"' "$focused" '","title":"Print directory","subject":{"type":"command","command":"pwd","cwd":"/tmp"},"options":[{"optionId":"always","kind":"allow_always"},{"optionId":"once","kind":"allow_once"},{"optionId":"reject","kind":"reject_once"}]}}'
                if [ "$scenario" = cancel ]; then
                  while [ ! -f user-saw-prompt ]; do sleep 0.02; done
                  printf '%s\n' '{"jsonrpc":"2.0","method":"$/cancel_request","params":{"requestId":99}}'
                fi
                read_line permission
                printf '%s\n' '{"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"fixture-session","update":{"sessionUpdate":"state_update","state":"idle","stopReason":"end_turn"}}}'
                """.Replace("__SCENARIO__", scenario, StringComparison.Ordinal) + "\n");
            File.SetUnixFileMode(agent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var request = new ProviderTurnRequest(root.FullName, "Hello",
                new("fixture", ProviderDriverKind.AcpRegistry, "target", ""), RuntimeMode.FullAccess, InteractionMode.Default,
                new(agent, [], new Dictionary<string, string>()), new(AcpV2Preview: true));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var events = new List<ProviderStreamEvent>();
            ProviderApproval? approval = null;
            await foreach (var item in new AcpClientDriver(ProviderDriverKind.AcpRegistry).ExecuteTurnAsync(request, deadline.Token))
            {
                events.Add(item);
                if (item.Kind != ProviderStreamEventKind.ApprovalRequired) continue;
                approval = Assert.IsType<ProviderApproval>(item.Approval);
                Assert.Contains("pwd", approval.Action);
                if (scenario == "cancel")
                    File.WriteAllText(Path.Combine(root.FullName, "user-saw-prompt"), "");
                else
                    Assert.True(approval.TryDecide(scenario == "allow" ? ProviderApprovalDecision.AllowOnce : ProviderApprovalDecision.Deny));
            }

            using var model = Read("model");
            Assert.Equal("session/set_config_option", model.RootElement.GetProperty("method").GetString());
            var parameters = model.RootElement.GetProperty("params");
            Assert.Equal("active-model", parameters.GetProperty("configId").GetString());
            Assert.Equal("id", parameters.GetProperty("type").GetString());
            Assert.Equal("target", parameters.GetProperty("value").GetString());

            if (expectedOutcome is null)
            {
                Assert.Equal(ProviderStreamEventKind.Error, events[^1].Kind);
                Assert.False(File.Exists(Path.Combine(root.FullName, "unexpected")));
                Assert.False(File.Exists(Path.Combine(root.FullName, "prompt")));
                return;
            }
            using var permission = Read("permission");
            var result = permission.RootElement.GetProperty("result").GetProperty("outcome");
            Assert.Equal(expectedOutcome, result.GetProperty("outcome").GetString());
            Assert.Equal(expectedOption, result.TryGetProperty("optionId", out var chosen) ? chosen.GetString() : null);
            if (scenario == "foreign") Assert.Null(approval);
            else Assert.NotNull(approval);
            if (scenario == "cancel") Assert.False(approval!.TryDecide(ProviderApprovalDecision.AllowOnce));
            Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);

            JsonDocument Read(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, name)));
        }
        finally { root.Delete(recursive: true); }
    }
}
