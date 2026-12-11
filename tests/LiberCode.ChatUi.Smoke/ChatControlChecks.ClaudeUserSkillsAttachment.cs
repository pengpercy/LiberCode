using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeClaudeUserSkillsWithAttachment()
    {
        if (!OperatingSystem.IsLinux()) return;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Require(home == Environment.GetEnvironmentVariable("LIBERCODE_CLAUDE_SKILL_FIXTURE_HOME") &&
            Path.GetFileName(home).StartsWith("libercode-claude-skill-home-", StringComparison.Ordinal),
            "this wire fixture must use a dedicated synthetic HOME");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "claude-explicit-skills-fixture";
        const string draft = "$interrogate then $review then $implement the fixes";
        var scratch = Directory.CreateTempSubdirectory("libercode-claude-skill-attachment-");
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var workspace = scratch.CreateSubdirectory("workspace");
            var profile = workspace.CreateSubdirectory("profile");
            var skills = profile.CreateSubdirectory("skills");
            string AddSkill(string name, bool userOnly)
            {
                var path = Path.Combine(skills.CreateSubdirectory(name).FullName, "SKILL.md");
                File.WriteAllText(path, $"---\nname: {name}\ndescription: Fixture {name}\ndisable-model-invocation: {(userOnly ? "true" : "false")}\n---\nInert local fixture instructions.\n");
                return path;
            }
            var earlyUserOnly = AddSkill("interrogate", userOnly: true);
            var earlyOrdinary = AddSkill("review", userOnly: false);
            AddSkill("implement", userOnly: true);

            var fake = Path.Combine(scratch.FullName, "claude-stdio-fixture");
            File.WriteAllText(fake, """
                #!/bin/sh
                case " $* " in
                  *' --version '*) printf '%s\n' '2.1.81 (fixture)'; exit 0 ;;
                esac
                [ "$CLAUDE_CONFIG_DIR" = "$PWD/profile" ] || exit 21
                while IFS= read -r line; do
                  case "$line" in
                    *'"request_id":"composer"'*)
                      printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"composer","response":{"commands":[]}}}'
                      exit 0 ;;
                    *'"request_id":"libercode-initialize"'*)
                      printf '%s\n' '{"type":"system","subtype":"init","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8"}'
                      printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-initialize","response":{}}}' ;;
                    *'"request_id":"libercode-model-settings"'*)
                      printf '%s\n' '{"type":"control_response","response":{"subtype":"success","request_id":"libercode-model-settings","response":{}}}' ;;
                    *'"type":"user"'*)
                      printf '%s\n' "$line" >> fixture-user-wire.ndjson
                      printf '%s\n' '{"type":"result","result":"synthetic completion","is_error":false}'
                      exit 0 ;;
                    *) exit 22 ;;
                  esac
                done
                """ + "\n");
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            using var store = new SqliteOrchestrationEngine(Path.Combine(scratch.FullName, "fixture.db"));
            var selection = new ModelSelection("fixture-claude-skills", ProviderDriverKind.Claude, "fixture-model", "ultrathink");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline Claude", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, ["ultrathink"], "ultrathink")],
                new ProviderConfiguration(BinaryPath: fake, HomePath: profile.FullName));
            store.WriteSetting("providers.configured",
                JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider }, LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting($"project.location:{projectId}", workspace.FullName);
            var thread = store.CreateThread(projectId, "Fixture", "Explicit skills with PDF", selection, RuntimeMode.ApprovalRequired);
            var model = vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(model.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(model.Settings,
                [new SettingsProvider[] { new(provider) }]);
            model.ActiveThread = null;
            model.ActiveThread = model.Threads.Single(t => t.ThreadId == thread.ThreadId);

            var composer = new Composer { DataContext = model };
            window = new Window { Width = 980, Height = 460, Content = composer };
            window.Show();
            model.ComposerText = draft;
            using (var pdf = new MemoryStream("%PDF-1.4\n% synthetic only\n"u8.ToArray()))
                model.Attachments.Add(Task.Run(() => ComposerAttachment.ReadAsync("requirements.pdf", pdf)).GetAwaiter().GetResult());
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            Pump(130);
            Require(send.IsEffectivelyVisible && send.IsEffectivelyEnabled, "the real Composer Send control is enabled");
            Click(window, send);
            var wirePath = Path.Combine(workspace.FullName, "fixture-user-wire.ndjson");
            for (var i = 0; i < 450 &&
                (!File.Exists(wirePath) || model.IsActiveThreadRunning || store.GetThread(thread.ThreadId)!.Turns.Count != 1); i++)
                Pump(20);

            var saved = store.GetThread(thread.ThreadId)!.Turns.SingleOrDefault();
            Require(File.Exists(wirePath) && saved?.Execution?.Status == ThreadStatus.Completed && saved.UserMessage == draft,
                "one genuine native Composer turn reaches the inert Claude stdio endpoint and settles");
            var pdfPath = saved?.Attachments?.SingleOrDefault()?.FilePath;
            Require(pdfPath is { Length: > 0 } && File.Exists(pdfPath), "the user's PDF was persisted locally for this turn");
            var input = File.ReadAllLines(wirePath);
            Require(input.Length == 1, "only one user input frame is sent");
            using var json = JsonDocument.Parse(input[0]);
            var blocks = json.RootElement.GetProperty("message").GetProperty("content").EnumerateArray().ToArray();
            Require(blocks.Length == 2 && blocks.All(b => b.GetProperty("type").GetString() == "text"),
                "Claude receives the current draft and trailing explicit skill in two ordered text blocks");
            var first = blocks[0].GetProperty("text").GetString()!;
            var last = blocks[1].GetProperty("text").GetString()!;
            Require(first.Contains("/interrogate", StringComparison.Ordinal) &&
                first.Contains(earlyUserOnly, StringComparison.Ordinal) &&
                first.Contains("/review", StringComparison.Ordinal) &&
                !first.Contains(earlyOrdinary, StringComparison.Ordinal) &&
                first.Contains("/implement the fixes", StringComparison.Ordinal),
                "only the earlier user-only Claude skill receives its path in the canonical explicit draft");
            Require(last.StartsWith("/implement the fixes", StringComparison.Ordinal) &&
                first.Split(pdfPath!, StringSplitOptions.None).Length == 2 &&
                last.Split(pdfPath!, StringSplitOptions.None).Length == 2,
                "the same PDF path is included once in each block, including the last explicit skill");
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            scratch.Delete(recursive: true);
        }
    }
}
