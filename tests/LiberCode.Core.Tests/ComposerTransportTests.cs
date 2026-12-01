using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerTransportTests
{
    [Fact]
    public async Task AttachmentsArePassedAsImageBytesAndRealFilePaths()
    {
        var root = Directory.CreateTempSubdirectory("libercode-composer-");
        try
        {
            byte[] bytes = [0x89, 0x50, 0x4e, 0x47];
            var image = Path.Combine(root.FullName, "image.png");
            await File.WriteAllBytesAsync(image, bytes);
            var file = new MessageAttachment("draft.md", "application/octet-stream", Path.Combine(root.FullName, "draft.md"));
            var selection = new ModelSelection("fixture", ProviderDriverKind.Claude, "fixture", "");
            var request = new ProviderTurnRequest(root.FullName, "Describe this", selection, RuntimeMode.Auto, InteractionMode.Default,
                Attachments: [new("image.png", "image/png", image), file], TrailingCommandText: "/skill data");

            using var claude = JsonDocument.Parse(await ProviderAttachmentInput.ClaudeMessageAsync(request, default));
            var content = claude.RootElement.GetProperty("message").GetProperty("content");
            Assert.Contains("Attached files (local paths)", content[0].GetProperty("text").GetString());
            Assert.Contains(JsonSerializer.Serialize(file.FilePath), content[0].GetProperty("text").GetString());
            var imageSource = content[1].GetProperty("source");
            Assert.Equal("image/png", imageSource.GetProperty("media_type").GetString());
            Assert.Equal(bytes, imageSource.GetProperty("data").GetBytesFromBase64());
            Assert.Equal("/skill data", content[2].GetProperty("text").GetString());

            using var acp = JsonDocument.Parse(await ProviderAttachmentInput.AcpMessageAsync(request, "test-session", 3, default));
            var parameters = acp.RootElement.GetProperty("params");
            Assert.Equal("test-session", parameters.GetProperty("sessionId").GetString());
            var blocks = parameters.GetProperty("prompt");
            Assert.Equal("image", blocks[1].GetProperty("type").GetString());
            Assert.Equal(bytes, blocks[1].GetProperty("data").GetBytesFromBase64());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void SentAttachmentMetadataSurvivesReloadAlongsideOlderTurns()
    {
        var root = Directory.CreateTempSubdirectory("libercode-composer-");
        try
        {
            var db = Path.Combine(root.FullName, "test.db");
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture", "");
            var attached = new MessageAttachment("image.png", "image/png", Path.Combine(root.FullName, "image.png"));
            string threadId;
            using (var engine = new SqliteOrchestrationEngine(db))
            {
                threadId = engine.CreateThread("project", "Project", "Thread", selection).ThreadId;
                engine.AppendTurn(threadId, "Old prompt", "Response", selection);
                engine.AppendTurn(threadId, "", "Image response", selection, attachments: [attached]);
            }
            using var reopened = new SqliteOrchestrationEngine(db);
            var turns = reopened.GetThread(threadId)!.Turns;
            Assert.Null(turns[0].Attachments);
            Assert.Equal(attached, Assert.Single(turns[1].Attachments!));
            Assert.Empty(turns[1].UserMessage);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task CodexInventoryUsesTheCurrentWorkspaceAndOmitsDisabledSkills()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-composer-");
        try
        {
            var executable = Path.Combine(root.FullName, "codex-fixture");
            await File.WriteAllTextAsync(executable, """
                #!/bin/sh
                [ "$1" = app-server ] && [ -f skill-fixture ] || exit 4
                while IFS= read -r line; do
                  case "$line" in
                    *'"method":"initialize"'*) printf '%s\n' '{"id":1,"result":{}}' ;;
                    *'"method":"skills/list"'*) printf '%s\n' '{"id":2,"result":{"data":[{"skills":[{"name":"workspace-skill","enabled":true,"description":"Local","path":"/workspace/SKILL.md"},{"name":"disabled","enabled":false}]}]}}' ;;
                  esac
                done
                """);
            File.SetUnixFileMode(executable, UnixFileMode.UserExecute | UnixFileMode.UserRead | UnixFileMode.UserWrite);
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "skill-fixture"), "");
            var instance = BuiltInProviderCatalog.GetDefaultInstances().Single(item => item.Driver == ProviderDriverKind.Codex) with
            {
                Configuration = new(BinaryPath: executable)
            };
            var result = await new ProviderSetup(root.FullName).ReadComposerCapabilitiesAsync(instance, root.FullName, "", default);
            var skill = Assert.Single(result.Actions);
            Assert.True(skill.IsSkill);
            Assert.Equal("workspace-skill", skill.Name);
            Assert.Equal("/workspace/SKILL.md", skill.FilePath);
        }
        finally { root.Delete(recursive: true); }
    }
}
