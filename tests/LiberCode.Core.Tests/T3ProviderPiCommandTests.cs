using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ProviderPiCommandTests
{
    // T3 15a3ce8 packages/provider-pi/src/server/commands.test.ts:
    // "maps current Pi skill metadata to T3's user and project skill scopes"
    [Fact]
    public async Task MapsNativeWorkspaceSkillMetadataThroughComposerDiscovery()
    {
        if (OperatingSystem.IsWindows()) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-t3-pi-commands-");
        try
        {
            var binary = await ExecutableFixture.WriteAsync(Path.Combine(fixture.FullName, "pi"), """
                #!/usr/bin/env python3
                import json, sys
                from pathlib import Path
                request=json.loads(sys.stdin.readline())
                assert request["type"] == "get_commands"
                Path("rpc-command").write_text(request["type"])
                items=[
                    {"name":"skill:global-review","description":"Review changes.","source":"skill",
                     "sourceInfo":{"path":"/home/test/.agents/skills/global-review/SKILL.md","scope":"user"}},
                    {"name":"skill:project-deploy","description":"Deploy this project.","source":"skill",
                     "sourceInfo":{"path":"/workspace/.agents/skills/project-deploy/SKILL.md","scope":"project"}},
                    {"name":"hello","description":"Say hello.","source":"extension"},
                    {"name":"compact","description":"Shadow command","source":"extension"},
                    {"name":"skill:alias","source":"skill","location":"workspace",
                     "interface":{"displayName":"Alias title","shortDescription":"Alias guidance"}}
                ]
                print(json.dumps({"id":request["id"],"type":"response","command":"get_commands","success":True,
                                  "data":{"commands":items}}),flush=True)
                """);
            var instance = new ProviderInstanceInfo("pi-fixture", ProviderDriverKind.Pi, "Pi", "", true, true, [],
                new(BinaryPath: binary));
            var setup = new ProviderSetup(Path.Combine(fixture.FullName, "app"));
            var discovered = await setup.ReadComposerCapabilitiesAsync(instance, fixture.FullName, "", CancellationToken.None);
            Assert.Equal("get_commands", await File.ReadAllTextAsync(Path.Combine(fixture.FullName, "rpc-command")));
            var skills = discovered.Actions.Where(action => action.IsSkill).ToArray();
            Assert.Equal(new ProviderComposerAction("global-review", "Review changes.", true,
                "/home/test/.agents/skills/global-review/SKILL.md", "user",
                NativeSourceIdentity: "/home/test/.agents/skills/global-review/SKILL.md"), skills[0]);
            Assert.Equal(new ProviderComposerAction("project-deploy", "Deploy this project.", true,
                "/workspace/.agents/skills/project-deploy/SKILL.md", "project",
                NativeSourceIdentity: "/workspace/.agents/skills/project-deploy/SKILL.md"), skills[1]);
            Assert.Equal(new ProviderComposerAction("alias", "", true, null, "project", "Alias title", "Alias guidance", "pi:skill:alias"), skills[2]);
            Assert.Equal([new("compact", "Summarize the conversation and reduce context usage"), new("hello", "Say hello.")],
                discovered.Actions.Where(action => !action.IsSkill));
        }
        finally { fixture.Delete(recursive: true); }
    }
}
