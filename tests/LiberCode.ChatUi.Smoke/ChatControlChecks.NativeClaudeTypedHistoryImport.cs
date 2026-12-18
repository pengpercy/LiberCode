using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen AgentSessionScanner.test.ts:1870–1949. No actual provider process or remote source.
    internal static void NativeClaudeTypedHistoryImport()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("native-claude-typed-history-import-");
        try
        {
            var home = fixture.CreateSubdirectory("claude").FullName;
            var good = fixture.CreateSubdirectory("workspace").FullName;
            const string title = "Fix authentication";
            const string typed = "<command-name>/review</command-name>\n<command-message>review</command-message>\n<command-args>the login flow</command-args>";
            const string command = "/review the login flow";
            const string consoleOutput = "<local-command-stdout>Enabled plan mode</local-command-stdout>";
            const string shellInput = "<bash-input>npm test</bash-input>";
            const string shellOutput = "<bash-stdout>1 passed</bash-stdout><bash-stderr></bash-stderr>";
            const string notice = "<task-notification>\n<task-id>a1</task-id>\n<status>completed</status>\n</task-notification>";
            const string interrupted = "[Request interrupted by user for tool use]";
            const string reply = "Updated the login flow";
            const string diagnostic = "The provider request failed";
            const string model = "claude-sonnet-5";
            const string scratchReminder = "<system-reminder>\nThe user started this session without choosing a project folder, so your working directory is a scratch workspace the app created for it: /fixture.\n</system-reminder>\n";
            const string quoted = "> " + typed;
            const string inline = "Keep this literal " + shellInput;
            const string trailing = consoleOutput + " Keep this literal sentence";
            var records = new List<string>
            {
                "not valid json",
                JsonSerializer.Serialize(new { type = "ai-title", aiTitle = title }),
                JsonSerializer.Serialize(new { type = "user", isMeta = true, cwd = good, sessionId = "session-exact", message = new { content = "Injected skill instructions" } }),
                JsonSerializer.Serialize(new { type = "user", isCompactSummary = true, cwd = good, sessionId = "session-exact", message = new { content = "Injected compaction summary" } }),
                Record("exact", "user", "2026-08-24T10:00:00.000Z", new[] { new { type = "text", text = title } }),
                Record("exact", "user", "", new[] { new { type = "tool_result", text = "hidden" } })
            };
            records.AddRange(new[] { typed, consoleOutput, shellInput, shellOutput, notice, interrupted }
                .Select(body => Record("exact", "user", "", body)));
            records.Add(Record("exact", "assistant", "", new[] { new { type = "text", text = reply } }, model));
            records.Add(Record("exact", "assistant", "", new[] { new { type = "text", text = diagnostic } }, "<synthetic>"));
            Write("exact", records);
            Write("quoted", [Record("quoted", "user", "", quoted)]);
            Write("inline", [Record("inline", "user", "", inline)]);
            Write("scratch", [Record("scratch", "user", "", scratchReminder + shellInput)]);
            Write("trailing", [Record("trailing", "user", "", trailing)]);
            var db = Path.Combine(fixture.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:inbox", fixture.FullName);
            var inbox = store.CreateThread("inbox", "Fixture", "Inbox", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = inbox };
            var settings = vm.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            var provider = new ProviderInstanceInfo("fixture", ProviderDriverKind.Claude, "Claude", "", false, false, [],
                new ProviderConfiguration(BinaryPath: Path.Combine(home, "unused-provider"), HomePath: home));
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var view = new ProjectSettingsView { DataContext = settings };
            var window = new Window { Width = 980, Height = 820, Content = new ScrollViewer { Content = view } };
            window.Show();
            try
            {
                Pump(150);
                Press(ButtonFor(settings.OpenProjectImportCommand));
                var device = settings.ProjectImportDevice;
                Require(settings.IsProjectImportOpen && device is { Host.Length: 0 } && Directory.Exists(good),
                    "the real import picker and fixture working directory are owned locally");
                Press(ButtonFor(settings.ScanImportProjectsCommand));
                WaitFor(() => !settings.IsProjectImportBusy && Choices().Length == 1 &&
                    Choices().Length == settings.ImportProjectChoices.Count, "the local workspace is physically listed");
                var box = Choices().Single();
                var found = (ImportedProjectChoice)box.DataContext!;
                Require(ReferenceEquals(device, settings.ProjectImportDevice) && found.Location == good &&
                    found.Sessions.Count == 5 && found.Sessions.Single(row => row.Id == "session-exact").Title == title &&
                    store.ReadProjectLocations().Count == 1 && vm.ActiveThread?.ThreadId == inbox.ThreadId,
                    "the Settings scan found the one local project and all five local receipts without early registration");

                var setup = new ProviderSetup(fixture.FullName);
                var scan = Task.Run(() => setup.ScanNativeSessionsAsync(provider, CancellationToken.None)).GetAwaiter().GetResult();
                var exact = scan.Single(row => row.Id == "session-exact");
                var history = Task.Run(() => setup.ReadNativeSessionAsync(exact, CancellationToken.None)).GetAwaiter().GetResult();
                var visible = history.Messages.Select(item => (item.Role, item.Content)).ToArray();
                Require(scan.Count == 5 && exact.Title == title && history.Model == model && history.Candidate.Folder == good &&
                    history.Candidate.Id == exact.Id && history.Candidate.Provider.InstanceId == provider.InstanceId,
                    "production reads the exact scanned local ID and preserves the actual saved title and non-synthetic model");
                foreach (var (id, literal) in new[] { ("quoted", quoted), ("inline", inline), ("scratch", shellInput), ("trailing", trailing) })
                {
                    var opaque = Task.Run(() => setup.ReadNativeSessionAsync(scan.Single(row => row.Id == "session-" + id), CancellationToken.None))
                        .GetAwaiter().GetResult();
                    Require(opaque.Messages is [{ Role: "user" }] && opaque.Messages[0].Content == literal,
                        "a quoted, inline, post-Scratch or trailing-text lookalike is literal: " + id);
                }
                Console.WriteLine("Native Claude typed history preflight: mounted local scan and exact source receipt.");
                (string, string)[] old =
                [
                    ("user", title), ("user", typed), ("user", consoleOutput), ("user", shellInput), ("user", shellOutput),
                    ("user", notice), ("user", interrupted), ("assistant", reply), ("assistant", diagnostic)
                ];
                (string, string)[] expected =
                [
                    ("user", title), ("user", command), ("user", "!npm test"), ("assistant", reply), ("assistant", diagnostic)
                ];
                Press(box);
                Require(found.IsSelected && settings.IncludeProjectSessions, "a real click selects the admitted workspace and its histories");
                Press(ButtonFor(settings.ImportSelectedProjectsCommand));
                WaitFor(() => !settings.IsProjectImportBusy && !found.IsSelected, "the real local apply finishes");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var locations = reopened.ReadProjectLocations();
                var threads = reopened.ListThreads();
                var imports = threads.Where(row => row.ImportedConversation is not null)
                    .ToDictionary(row => row.ImportedConversation!.SessionId, StringComparer.Ordinal);
                var review = imports["session-exact"];
                if (visible.SequenceEqual(old) &&
                    review.Turns.Select(turn => turn.UserMessage).SequenceEqual(old.Where(item => item.Item1 == "user").Select(item => item.Item2)) &&
                    review.Turns[^1].AssistantMarkdown == reply + "\n\n" + diagnostic)
                    Console.WriteLine("Native Claude typed history old outcome: nine exact messages leak six raw wrappers into durable history.");
                Require(visible.SequenceEqual(expected),
                    "Native Claude typed history red: normalize typed command and shell input, omit generated records, and keep both replies.");
                Require(ReferenceEquals(device, settings.ProjectImportDevice) && locations.Count == 2 &&
                    locations["inbox"] == fixture.FullName && locations[review.ProjectId] == good && threads.Count == 6 &&
                    review.Title == title && review.Selection.ModelId == model &&
                    review.ImportedConversation is { InstanceId: "fixture" } receipt &&
                    receipt.Folder == good && receipt.ConfiguredHome == home &&
                    review.Turns.Select(turn => (turn.UserMessage, turn.AssistantMarkdown)).SequenceEqual(
                        new[] { (title, ""), (command, ""), ("!npm test", reply + "\n\n" + diagnostic) }) &&
                    review.Turns.All(turn => turn.Execution is { Started: false }) &&
                    imports["session-quoted"].Turns is [{ UserMessage: quoted }] &&
                    imports["session-inline"].Turns is [{ UserMessage: inline }] &&
                    imports["session-scratch"].Turns is [{ UserMessage: shellInput }] &&
                    imports["session-trailing"].Turns is [{ UserMessage: trailing }] &&
                    vm.ActiveThread?.ThreadId == inbox.ThreadId && reopened.GetThread(inbox.ThreadId)!.Turns.Count == 0 &&
                    reopened.ReadComposerQueue().Count == 0,
                    "reopened SQLite shows only normalized inert user turns and original replies, preserves opaque text, never sends or navigates");
                Console.WriteLine("Native Claude typed history: exact five ProviderSetup messages and reopened local transcript.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }

            string Record(string id, string role, string timestamp, object content, string modelId = "") =>
                JsonSerializer.Serialize(new
                {
                    type = role, cwd = good, sessionId = "session-" + id, timestamp,
                    message = new { role, content, model = modelId }
                });

            void Write(string id, IEnumerable<string> records)
            {
                var group = Directory.CreateDirectory(Path.Combine(home, "projects", "-slug-" + id));
                File.WriteAllText(Path.Combine(group.FullName, "session.jsonl"), string.Join("\n", records) + "\n");
            }

            Button ButtonFor(ICommand command) => view.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));
            CheckBox[] Choices() => view.GetVisualDescendants().OfType<CheckBox>()
                .Where(check => check.IsEffectivelyVisible && check.DataContext is ImportedProjectChoice).ToArray();
            void Press(Button button)
            {
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 &&
                    window.InputHitTest(Center(button, window)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "actual owned import control has a physical hit point");
                Click(window, button);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
