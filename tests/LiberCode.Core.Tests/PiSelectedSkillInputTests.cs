using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PiSelectedSkillInputTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task LocalPiLoadsRegisteredSkillsOnceWithoutChangingInputOrImage(bool explicitSkill, bool authorized)
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("libercode-pi-skills-");
        try
        {
            var profile = Directory.CreateDirectory(Path.Combine(root.FullName, "profile")).FullName;
            var alpha = Path.Combine(Directory.CreateDirectory(Path.Combine(root.FullName, "alpha")).FullName, "SKILL.md");
            var beta = Path.Combine(Directory.CreateDirectory(Path.Combine(root.FullName, "beta")).FullName, "SKILL.md");
            var unlisted = Path.Combine(root.FullName, "unlisted.md");
            await File.WriteAllTextAsync(alpha, "---\nname: alpha\n---\nALPHA_INSTRUCTIONS\n");
            await File.WriteAllTextAsync(beta, "BETA_INSTRUCTIONS\n");
            await File.WriteAllTextAsync(unlisted, "UNLISTED_NOT_FOR_PROMPT\n");
            var image = Path.Combine(root.FullName, "sample.png");
            byte[] bytes = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2];
            await File.WriteAllBytesAsync(image, bytes);
            var cli = await ExecutableFixture.WriteAsync(Path.Combine(root.FullName, "pi-fixture"), """
                #!/bin/sh
                [ "$PI_CODING_AGENT_DIR" = "$PWD/profile" ] || exit 11
                while IFS= read -r line; do
                  printf '%s\n' "$line" >> frames
                  case "$line" in
                    *'"id":"1","type":"get_commands"'*) printf '%s\n' "$FIXTURE_INVENTORY" ;;
                    *'"id":"prompt","type":"prompt"'*) printf '%s\n' '{"type":"agent_end"}'; exit 0 ;;
                    *) exit 12 ;;
                  esac
                done
                """);
            var prompt = (explicitSkill ? "/skill:alpha use" : "Please use") +
                " the $alpha philosophy, then $beta and $alpha\n```ts\n  const x = 1;\n```\nLeave $unknown and $addon untouched";
            var catalog = JsonSerializer.Serialize(new { id = "1", type = "response", command = "get_commands", success = true,
                data = new { commands = new[] { Entry("alpha", "skill", alpha), Entry("beta", "skill", beta), Entry("addon", "extension", unlisted) } } });
            var launch = new ProviderLaunch(cli, [], new Dictionary<string, string>
                { ["HOME"] = profile, ["PI_CODING_AGENT_DIR"] = profile, ["FIXTURE_INVENTORY"] = catalog });
            var request = new ProviderTurnRequest(root.FullName, prompt, new("fixture", ProviderDriverKind.Pi, "default", ""),
                RuntimeMode.FullAccess, InteractionMode.Default, launch,
                Attachments: [new("sample.png", "image/png", image)]);
            typeof(ProviderTurnRequest).GetProperty("ExpandPiSkillReferences")?.SetValue(request, authorized);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var events = await ExecutableFixture.RunAsync(async () =>
            {
                var result = new List<ProviderStreamEvent>();
                await foreach (var item in ProviderSetup.ExecutePiTurnAsync(request, timeout.Token)) result.Add(item);
                return result;
            });
            Assert.Equal(ProviderStreamEventKind.Completed, events[^1].Kind);
            var frames = await File.ReadAllLinesAsync(Path.Combine(root.FullName, "frames"));
            Assert.Equal(authorized ? 2 : 1, frames.Length);
            using var frame = JsonDocument.Parse(frames[^1]);
            var wire = frame.RootElement;
            Assert.Equal("prompt", wire.GetProperty("type").GetString());
            var text = wire.GetProperty("message").GetString()!;
            if (authorized)
            {
                using var discovery = JsonDocument.Parse(frames[0]);
                Assert.Equal("get_commands", discovery.RootElement.GetProperty("type").GetString());
                Assert.StartsWith(prompt + "\n\n", text);
                Assert.Equal(explicitSkill ? 1 : 2, text.Split("ALPHA_INSTRUCTIONS").Length);
                Assert.Equal(2, text.Split("BETA_INSTRUCTIONS").Length);
                if (!explicitSkill) Assert.Contains($"References are relative to {Path.GetDirectoryName(alpha)}.", text);
                Assert.Contains($"References are relative to {Path.GetDirectoryName(beta)}.", text);
            }
            else Assert.Equal(prompt, text);
            Assert.DoesNotContain("UNLISTED_NOT_FOR_PROMPT", text);
            Assert.DoesNotContain("name: alpha", text);
            var attachment = Assert.Single(wire.GetProperty("images").EnumerateArray());
            Assert.Equal("image/png", attachment.GetProperty("mimeType").GetString());
            Assert.Equal(Convert.ToBase64String(bytes), attachment.GetProperty("data").GetString());
        }
        finally { root.Delete(recursive: true); }
    }

    private static object Entry(string name, string source, string path) => new { name = "skill:" + name, source, sourceInfo = new { path } };
}
