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
    // Frozen AgentSessionScanner.test.ts:573–587. No actual provider process or remote source.
    internal static void NativeProjectImportMissingCwd()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("native-import-missing-cwd-");
        try
        {
            var home = fixture.CreateSubdirectory("claude").FullName;
            var workspaces = fixture.CreateSubdirectory("workspaces");
            var good = workspaces.CreateSubdirectory("retained-project").FullName;
            var transient = workspaces.CreateSubdirectory("moved-after-scan").FullName;
            var missing = Path.Combine(workspaces.FullName, "does-not-exist");
            var relocated = Path.Combine(workspaces.FullName, "moved-outside-selection");
            var existingFile = Path.Combine(workspaces.FullName, "not-a-directory");
            File.WriteAllText(existingFile, "ordinary file");
            Write("missing", missing);
            Write("retained", good);
            Write("transient", transient);
            Write("file", existingFile);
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
                Require(settings.IsProjectImportOpen && device is { Host.Length: 0 } &&
                    !Directory.Exists(missing) && Directory.Exists(good) && Directory.Exists(transient) && File.Exists(existingFile),
                    "local route owns exact synthetic provider home and the present/missing directory fixtures");
                Press(ButtonFor(settings.ScanImportProjectsCommand));
                WaitFor(() => !settings.IsProjectImportBusy && Choices().Length >= 2 &&
                    Choices().Length == settings.ImportProjectChoices.Count, "actual local scan presents both existing candidates");
                var scanned = Choices().Select(box => (ImportedProjectChoice)box.DataContext!).ToArray();
                Require(ReferenceEquals(device, settings.ProjectImportDevice) &&
                    scanned.Any(row => row.Location == good && row.Sessions is [{ Id: "session-retained" }]) &&
                    scanned.Any(row => row.Location == transient && row.Sessions is [{ Id: "session-transient" }]) &&
                    store.ReadProjectLocations().Count == 1 && vm.ActiveThread?.ThreadId == inbox.ThreadId,
                    "the two real existing siblings mount from their exact records without registration or navigation");
                Console.WriteLine("Native missing import cwd preflight: real mounted local scan offers both existing sibling directories.");
                if (scanned.Any(row => row.Location == missing && row.Sessions is [{ Id: "session-missing" }]))
                    Console.WriteLine("Native missing import cwd old outcome: the nonexistent directory was offered as a project.");
                Require(scanned.Length == 2 && scanned.All(row => row.Location == good || row.Location == transient),
                    "Native missing import cwd red: a successful local scan must not offer a missing or non-directory cwd.");

                foreach (var box in Choices()) Press(box);
                Require(scanned.All(row => row.IsSelected) && settings.IncludeProjectSessions,
                    "the actual mounted checkboxes select both exact live candidates");
                // Move only our disposable empty fixture directory, not any product data.
                Directory.Move(transient, relocated);
                Press(ButtonFor(settings.ImportSelectedProjectsCommand));
                WaitFor(() => !settings.IsProjectImportBusy && scanned.All(row => !row.IsSelected),
                    "the local apply completes on the original picker route");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var locations = reopened.ReadProjectLocations();
                var threads = reopened.ListThreads();
                var imported = threads.Single(thread => thread.ImportedConversation is not null);
                Require(ReferenceEquals(device, settings.ProjectImportDevice) && locations.Count == 2 &&
                    locations["inbox"] == fixture.FullName && locations[imported.ProjectId] == good &&
                    threads.Count == 2 && imported.ImportedConversation is { InstanceId: "fixture", SessionId: "session-retained" } receipt &&
                    receipt.Folder == good && receipt.ConfiguredHome == home &&
                    imported.Turns is [{ UserMessage: "request-retained", Execution.Started: false }] &&
                    vm.ActiveThread?.ThreadId == inbox.ThreadId && reopened.GetThread(inbox.ThreadId)!.Turns.Count == 0 &&
                    reopened.ReadComposerQueue().Count == 0 && !Directory.Exists(missing) && !Directory.Exists(transient) &&
                    Directory.Exists(relocated) && File.ReadAllText(existingFile) == "ordinary file",
                    "only the still-existing sibling persists, with no recreated directories, provider work, drafts or queue writes");
                Console.WriteLine("Native missing import cwd: missing paths omitted; only the surviving selected sibling persisted.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }

            void Write(string id, string cwd)
            {
                var group = Directory.CreateDirectory(Path.Combine(home, "projects", "-slug-" + id));
                File.WriteAllText(Path.Combine(group.FullName, "session.jsonl"), JsonSerializer.Serialize(new
                {
                    type = "user", cwd, sessionId = "session-" + id, message = new { content = "request-" + id }
                }) + "\n");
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
