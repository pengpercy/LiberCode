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
    internal static void NativeProjectImportRoots()
    {
        // AgentSessionScanner.test.ts:591-616. Only the synthetic provider home contains transcripts.
        if (!OperatingSystem.IsLinux()) return; // Isolate the process home and temporary root on Linux.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-import-roots-");
        var oldHome = Environment.GetEnvironmentVariable("HOME");
        var oldTemp = Environment.GetEnvironmentVariable("TMPDIR");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var home = fixture.CreateSubdirectory("home");
            var temp = home.CreateSubdirectory("temporary");
            var data = home.CreateSubdirectory(".libercode");
            var project = temp.CreateSubdirectory("workspace");
            Environment.SetEnvironmentVariable("HOME", home.FullName);
            Environment.SetEnvironmentVariable("TMPDIR", temp.FullName);
            Require(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) == home.FullName &&
                Path.TrimEndingDirectorySeparator(Path.GetTempPath()) == temp.FullName,
                "the scanner test must use a private home and temporary root");
            var providerHome = fixture.CreateSubdirectory("claude");
            var roots = new[] { home.FullName, temp.FullName, data.FullName, project.FullName };
            for (var i = 0; i < roots.Length; i++)
            {
                var group = providerHome.CreateSubdirectory(Path.Combine("projects", $"-slug-{i}"));
                var file = Path.Combine(group.FullName, "session.jsonl");
                File.WriteAllText(file, JsonSerializer.Serialize(new
                {
                    type = "user", cwd = roots[i], sessionId = $"session-{i}", message = new { content = $"request-{i}" }
                }) + "\n");
                File.SetLastWriteTimeUtc(file, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(i));
            }
            var db = Path.Combine(fixture.FullName, "settings.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:inbox", fixture.FullName);
            var inbox = store.CreateThread("inbox", "Fixture", "Inbox", Selection);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = inbox };
            var settings = vm.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            var source = new ProviderInstanceInfo("fixture", ProviderDriverKind.Claude, "Claude", "", false, false, [],
                new ProviderConfiguration(BinaryPath: Path.Combine(providerHome.FullName, "nonexistent"), HomePath: providerHome.FullName));
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { source });
            var view = new ProjectSettingsView { DataContext = settings };
            window = new Window { Width = 980, Height = 820, Content = new ScrollViewer { Content = view } };
            window.Show();
            Pump(150);
            Button ButtonFor(ICommand command) => view.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));
            CheckBox[] Choices() => view.GetVisualDescendants().OfType<CheckBox>().Where(check =>
                check.IsEffectivelyVisible && check.DataContext is ImportedProjectChoice).ToArray();
            void Press(Button button)
            {
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 &&
                    window.InputHitTest(Center(button, window)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "the project import control owns its hit point");
                Click(window, button);
            }
            Press(ButtonFor(settings.OpenProjectImportCommand));
            Require(settings.IsProjectImportOpen && settings.ProjectImportDevice is { Host.Length: 0 },
                "the selected device must be local");
            Press(ButtonFor(settings.ScanImportProjectsCommand));
            WaitFor(() => !settings.IsProjectImportBusy && settings.ImportProjectChoices.Count > 0 &&
                Choices().Length == settings.ImportProjectChoices.Count, "all scanner choices render");
            var rows = Choices();
            var found = rows.Select(row => (ImportedProjectChoice)row.DataContext!).ToArray();
            var indices = found.Select(choice => Array.IndexOf(roots, choice.Location)).Order().ToArray();
            Console.WriteLine($"Project import root indices: [{string.Join(",", indices)}].");
            Require(found.Length == 1 && found[0].Location == project.FullName &&
                found[0].Sessions is [{ Id: "session-3" }] && ReferenceEquals(found[0], settings.ImportProjectChoices.Single()),
                "project import must omit the home, temporary and app data roots but keep the workspace");
            Press(rows.Single());
            Require(found[0].IsSelected && settings.IncludeProjectSessions, "the real checkbox selects only the workspace");
            Press(ButtonFor(settings.ImportSelectedProjectsCommand));
            WaitFor(() => !settings.IsProjectImportBusy && !found[0].IsSelected, "the workspace import completed");

            // Stale choices must not create even an empty project through the same Apply command.
            settings.ImportProjectChoices = roots.Take(3).Select(path =>
                new ImportedProjectChoice(Path.Combine(path, "."), []) { IsSelected = true }).ToArray();
            WaitFor(() => Choices().Length == 3, "the stale selection is mounted");
            Press(ButtonFor(settings.ImportSelectedProjectsCommand));
            WaitFor(() => !settings.IsProjectImportBusy && settings.ImportProjectChoices.All(row => !row.IsSelected),
                "a stale selection finished without a write");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var locations = reopened.ReadProjectLocations();
            var threads = reopened.ListThreads();
            var imported = threads.Single(thread => thread.ImportedConversation is not null);
            Require(locations.Count == 2 && locations["inbox"] == fixture.FullName && locations[imported.ProjectId] == project.FullName &&
                threads.Count == 2 && imported.ImportedConversation is { InstanceId: "fixture", SessionId: "session-3", Host.Length: 0 } receipt &&
                receipt.Folder == project.FullName && receipt.ConfiguredHome == providerHome.FullName &&
                imported.Turns is [{ UserMessage: "request-3", Execution.Started: false }] &&
                vm.ActiveThread?.ThreadId == inbox.ThreadId && reopened.GetThread(inbox.ThreadId)!.Turns.Count == 0,
                "reopened SQLite must contain only the original inbox and the untouched workspace import");
            Console.WriteLine("Project import persisted session-3 only; stale roots refused; active inbox unchanged.");
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("HOME", oldHome);
            Environment.SetEnvironmentVariable("TMPDIR", oldTemp);
            fixture.Delete(recursive: true);
        }
    }
}
