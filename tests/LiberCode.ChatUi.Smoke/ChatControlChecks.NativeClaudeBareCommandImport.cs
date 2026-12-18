using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen AgentSessionScanner.test.ts:2026–2053. No actual provider process or remote source.
    internal static void NativeClaudeBareCommandImport()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("native-claude-bare-command-import-");
        try
        {
            var home = fixture.CreateSubdirectory("claude").FullName;
            var good = fixture.CreateSubdirectory("workspace").FullName;
            const string abandoned = "<command-name>/clear</command-name>";
            const string replied = "<command-name>/review</command-name>";
            const string quoted = "> <command-name>/clear</command-name>";
            const string inline = "Keep this literal <command-name>/review</command-name>";
            const string answer = "Found two issues";
            const string scratchReminder = "<system-reminder>\nThe user started this session without choosing a project folder, so your working directory is a scratch workspace the app created for it: /fixture.\n</system-reminder>\n";
            Write("abandoned", abandoned);
            Write("answered", replied, answer);
            Write("quoted", quoted);
            Write("inline", inline);
            Write("scratch", scratchReminder + abandoned);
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
                    found.Sessions.Any(row => row.Id == "session-answered") &&
                    found.Sessions.Any(row => row.Id == "session-quoted") &&
                    found.Sessions.Any(row => row.Id == "session-inline") &&
                    found.Sessions.Any(row => row.Id == "session-scratch" && row.Title == abandoned) &&
                    store.ReadProjectLocations().Count == 1 && vm.ActiveThread?.ThreadId == inbox.ThreadId,
                    "the actual local scan reached both ordinary author rows and the answered wrapper before any registration");
                Console.WriteLine("Native bare Claude import preflight: local scanner sees answered, quoted and inline fixtures.");
                if (found.Sessions.Any(row => row.Id == "session-abandoned" && row.Title == abandoned))
                    Console.WriteLine("Native bare Claude import old outcome: the unanswered /clear wrapper was offered verbatim.");
                Require(found.Sessions.Count == 4 && found.Sessions.All(row => row.Id != "session-abandoned") &&
                    found.Sessions.Single(row => row.Id == "session-answered").Title == "/review",
                    "Native bare Claude import red: omit unanswered bare /clear and display the answered command as /review.");

                Press(box);
                Require(found.IsSelected && settings.IncludeProjectSessions, "a real click selects the admitted workspace and its histories");
                Press(ButtonFor(settings.ImportSelectedProjectsCommand));
                WaitFor(() => !settings.IsProjectImportBusy && !found.IsSelected, "the real local apply finishes");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var locations = reopened.ReadProjectLocations();
                var threads = reopened.ListThreads();
                var imports = threads.Where(row => row.ImportedConversation is not null)
                    .ToDictionary(row => row.ImportedConversation!.SessionId, StringComparer.Ordinal);
                var review = imports["session-answered"];
                Require(ReferenceEquals(device, settings.ProjectImportDevice) && locations.Count == 2 &&
                    locations["inbox"] == fixture.FullName && locations[review.ProjectId] == good && threads.Count == 5 &&
                    imports.Keys.Order().SequenceEqual(["session-answered", "session-inline", "session-quoted", "session-scratch"]) &&
                    review.Title == "/review" && review.ImportedConversation is { InstanceId: "fixture" } receipt &&
                    receipt.Folder == good && receipt.ConfiguredHome == home &&
                    review.Turns is [{ UserMessage: "/review", AssistantMarkdown: answer, Execution.Started: false }] &&
                    imports["session-quoted"].Turns is [{ UserMessage: quoted }] &&
                    imports["session-inline"].Turns is [{ UserMessage: inline }] &&
                    imports["session-scratch"].Turns is [{ UserMessage: abandoned }] &&
                    vm.ActiveThread?.ThreadId == inbox.ThreadId && reopened.GetThread(inbox.ThreadId)!.Turns.Count == 0 &&
                    reopened.ReadComposerQueue().Count == 0,
                    "reopened SQLite has inert exact title/body/answer, preserves quoted, inline and post-Scratch human lookalikes, and never sends or navigates");
                Console.WriteLine("Native bare Claude import: unanswered command omitted; answered slash title, body, reply and human literal text persisted.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }

            void Write(string id, string prompt, string? reply = null)
            {
                var group = Directory.CreateDirectory(Path.Combine(home, "projects", "-slug-" + id));
                var jsonl = JsonSerializer.Serialize(new
                {
                    type = "user", cwd = good, sessionId = "session-" + id, message = new { content = prompt }
                }) + "\n";
                if (reply is not null)
                    jsonl += JsonSerializer.Serialize(new
                    {
                        type = "assistant", cwd = good, sessionId = "session-" + id,
                        message = new { content = reply, model = "claude-sonnet-fixture" }
                    }) + "\n";
                File.WriteAllText(Path.Combine(group.FullName, "session.jsonl"), jsonl);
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
