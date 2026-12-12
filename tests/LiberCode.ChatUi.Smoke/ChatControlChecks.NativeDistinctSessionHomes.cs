using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDistinctSessionHomes()
    {
        // Frozen AgentSessionScanner.test.ts:415. All SDK homes, transcripts,
        // projects and durable state are disposable and no provider is started.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-native-distinct-sessions-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var path = Path.Combine(root.FullName, "settings.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("project.location:inbox", root.FullName);
            var inbox = store.CreateThread("inbox", "Fixture", "Inbox", Selection);
            var (personal, first) = Rollout("personal");
            var (work, second) = Rollout("work");
            var vm = workspace = new MainWindowViewModel(store);
            var settings = vm.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm,
                new[] { Instance("codex", personal), Instance("codex-personal", Path.Combine(personal, ".")), Instance("codex-work", work) });
            var view = new ProjectSettingsView { DataContext = settings };
            window = new Window { Width = 980, Height = 820, Content = new ScrollViewer { Content = view } };
            window.Show();
            Pump(150);
            Button ButtonFor(ICommand command) => view.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));
            Click(window, ButtonFor(settings.OpenProjectImportCommand));
            Require(settings.IsProjectImportOpen && settings.ProjectImportDevice is { Host.Length: 0 },
                "the mounted import view explicitly targets this device");
            Click(window, ButtonFor(settings.ScanImportProjectsCommand));
            WaitFor(() => !settings.IsProjectImportBusy && settings.ImportProjectChoices.Count == 2,
                "scanning the two temporary SDK homes finds both real projects");
            var rows = view.GetVisualDescendants().OfType<CheckBox>().Where(check =>
                check.IsEffectivelyVisible && check.DataContext is ImportedProjectChoice).ToArray();
            Require(rows.Length == 2 && settings.ImportProjectChoices.Select(choice => choice.Location)
                .ToHashSet(StringComparer.Ordinal).SetEquals([first, second]), "both project paths are rendered in the picker");
            Require(settings.ImportProjectChoices.All(choice => choice.Sessions.Count == 1),
                "one local Codex history directory shared across instances contributes only one session");
            foreach (var row in rows)
            {
                var choice = (ImportedProjectChoice)row.DataContext!;
                var expected = choice.Location == first ? "codex" : "codex-work";
                Require(choice.Sessions.Single().Provider.InstanceId == expected &&
                    row.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible && label.Text == choice.SessionCount),
                    "each rendered count belongs to its distinct source, even with identical native IDs");
                Click(window, row);
            }
            Require(settings.ImportProjectChoices.All(choice => choice.IsSelected) && settings.IncludeProjectSessions,
                "both temporary sources were selected through their actual checkboxes");
            Click(window, ButtonFor(settings.ImportSelectedProjectsCommand));
            WaitFor(() => !settings.IsProjectImportBusy && settings.ImportProjectChoices.All(choice => !choice.IsSelected),
                "the real import action settled");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var imported = reopened.ListThreads().Where(thread => thread.ImportedConversation is not null).ToArray();
            Require(imported.Length == 2 && imported.Any(thread => Owns(thread, "codex", personal, first, "personal")) &&
                imported.Any(thread => Owns(thread, "codex-work", work, second, "work")) &&
                vm.ActiveThread?.ThreadId == inbox.ThreadId && reopened.GetThread(inbox.ThreadId)!.Turns.Count == 0,
                "SQLite retains both real instance owners once, without sending or changing the open conversation");

            static bool Owns(ThreadRecord thread, string instance, string home, string folder, string prompt) =>
                thread.ImportedConversation is { SessionId: "same-id", Host.Length: 0 } receipt &&
                receipt.InstanceId == instance && receipt.ConfiguredHome == home && receipt.Folder == folder &&
                thread.Turns.Count == 1 && thread.Turns[0].UserMessage == prompt && thread.Turns[0].Execution?.Started == false;
            static ProviderInstanceInfo Instance(string name, string home) =>
                new(name, ProviderDriverKind.Codex, name, "", false, false, [],
                    new ProviderConfiguration(BinaryPath: Path.Combine(home, "nonexistent"), HomePath: home));
            (string Home, string Folder) Rollout(string name)
            {
                var home = root.CreateSubdirectory("home-" + name);
                var folder = root.CreateSubdirectory("workspace-" + name).FullName;
                var directory = home.CreateSubdirectory(Path.Combine("sessions", "2026", "01", "01"));
                File.WriteAllText(Path.Combine(directory.FullName, "rollout-session.jsonl"), $$$"""
                    {"type":"session_meta","payload":{"id":"same-id","cwd":"{{{JsonEncodedText.Encode(folder)}}}"}}
                    {"type":"event_msg","payload":{"type":"user_message","message":"{{{name}}}"}}
                    """);
                return (home.FullName, folder);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            root.Delete(recursive: true);
        }
    }
}
