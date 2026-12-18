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
    // Frozen AgentSessionScanner.test.ts:618–637. No actual provider process or remote source.
    internal static void NativeProjectImportT3WorktreeSandbox()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("native-project-import-t3-worktree-sandbox-");
        try
        {
            var home = fixture.CreateSubdirectory("claude").FullName;
            var blocked = Directory.CreateDirectory(Path.Combine(home, ".t3", "worktrees", "t3code", "wt-1")).FullName;
            var good = Directory.CreateDirectory(Path.Combine(home, ".t3", "worktrees-old", "project")).FullName;
            const string goodId = "session-ordinary";
            const string blockedId = "session-sandbox";
            const string goodPrompt = "An ordinary project conversation";
            const string blockedPrompt = "A temporary T3 worktree conversation";
            Write(blockedId, blocked, blockedPrompt);
            Write(goodId, good, goodPrompt);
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
                var scanner = new ProviderSetup(fixture.FullName);
                var source = Task.Run(() => scanner.ScanNativeSessionsAsync(provider, CancellationToken.None)).GetAwaiter().GetResult();
                Require(source.Count == 2 && source.Any(row => row.Id == blockedId && row.Folder == blocked) &&
                    source.Any(row => row.Id == goodId && row.Folder == good),
                    "both ordinary directories and their exact Claude source transcripts resolve before the project picker excludes sandboxes");
                Press(ButtonFor(settings.ScanImportProjectsCommand));
                WaitFor(() => !settings.IsProjectImportBusy && Choices().Length != 0 &&
                    Choices().Length == settings.ImportProjectChoices.Count, "the real local project scan completed with mounted checkboxes");
                var boxes = Choices();
                var found = boxes.Select(box => (ImportedProjectChoice)box.DataContext!).ToArray();
                var ordinary = found.Single(row => row.Location == good);
                Require(ReferenceEquals(device, settings.ProjectImportDevice) && Directory.Exists(blocked) &&
                    ordinary.Sessions is [{ Id: goodId, Title: goodPrompt }] &&
                    store.ReadProjectLocations().Count == 1 && vm.ActiveThread?.ThreadId == inbox.ThreadId,
                    "both fixture folders remain on disk and the safe path-component near miss is actually offered");
                Console.WriteLine("Native T3 worktree import preflight: exact sandbox source exists and ordinary sibling is mounted.");
                if (found.Length == 2 && found.Any(row => row.Location == blocked &&
                        row.Sessions is [{ Id: blockedId, Title: blockedPrompt }]))
                    Console.WriteLine("Native T3 worktree import old outcome: the exact sandbox was offered as a project.");
                Require(found.Length == 1 && ReferenceEquals(found[0], ordinary),
                    "Native T3 worktree import red: a conventional sandbox must not be offered as a project.");

                Press(boxes.Single(box => ReferenceEquals(box.DataContext, ordinary)));
                Require(ordinary.IsSelected && settings.IncludeProjectSessions,
                    "a real click selects the harmless ordinary workspace and its history");
                Press(ButtonFor(settings.ImportSelectedProjectsCommand));
                WaitFor(() => !settings.IsProjectImportBusy && !ordinary.IsSelected, "the real local apply finishes");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var locations = reopened.ReadProjectLocations();
                var threads = reopened.ListThreads();
                var imported = threads.Single(row => row.ImportedConversation is not null);
                Require(ReferenceEquals(device, settings.ProjectImportDevice) &&
                    locations.Count == 2 && locations["inbox"] == fixture.FullName &&
                    locations[imported.ProjectId] == good && !locations.Values.Contains(blocked) &&
                    threads.Count == 2 && imported.Title == goodPrompt &&
                    imported.ImportedConversation is { InstanceId: "fixture", SessionId: goodId } receipt &&
                    receipt.Folder == good && receipt.ConfiguredHome == home &&
                    imported.Turns is [{ UserMessage: goodPrompt, Execution.Started: false }] &&
                    vm.ActiveThread?.ThreadId == inbox.ThreadId && reopened.GetThread(inbox.ThreadId)!.Turns.Count == 0 &&
                    reopened.ReadComposerQueue().Count == 0 && Directory.Exists(blocked) && Directory.Exists(good),
                    "reopened SQLite admits only the ordinary project and conversation, with no deletion, execution or navigation");
                Console.WriteLine("Native T3 worktree import: only the ordinary workspace and its history persisted.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }

            void Write(string id, string workspace, string prompt)
            {
                var group = Directory.CreateDirectory(Path.Combine(home, "projects", "-slug-" + id));
                var jsonl = JsonSerializer.Serialize(new
                {
                    type = "user", cwd = workspace, sessionId = id, message = new { role = "user", content = prompt }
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
