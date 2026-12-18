using System.Diagnostics;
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
    private sealed class FrozenProjectImportClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal static void NativeProjectImportRecentDefault()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var now = new DateTimeOffset(2026, 8, 22, 12, 0, 0, TimeSpan.Zero);
        var fixture = Directory.CreateTempSubdirectory("native-project-import-recent-");
        var oldHome = Environment.GetEnvironmentVariable("HOME");
        var oldTemp = Environment.GetEnvironmentVariable("TMPDIR");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var home = fixture.CreateSubdirectory("home");
            var temp = home.CreateSubdirectory("temporary");
            var recent = fixture.CreateSubdirectory("recent");
            var old = fixture.CreateSubdirectory("older");
            Environment.SetEnvironmentVariable("HOME", home.FullName);
            Environment.SetEnvironmentVariable("TMPDIR", temp.FullName);
            Require(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) == home.FullName,
                "the scanner may only see its owned fixture home");
            InitGit(recent);
            InitGit(old);
            var providerHome = fixture.CreateSubdirectory("claude");
            WriteSessions("recent", recent.FullName, now.AddDays(-2), now.AddDays(-60));
            WriteSessions("older", old.FullName, now.AddDays(-52), now.AddDays(-1));
            var database = Path.Combine(fixture.FullName, "desktop.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:inbox", fixture.FullName);
            var inbox = store.CreateThread("inbox", "Fixture", "Inbox", Selection);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = inbox };
            // Keep old/candidate witness source identical; the old fixture uses
            // old behavior and has no need for a clock it never reads.
            var clock = new FrozenProjectImportClock(now);
            typeof(MainWindowViewModel).GetProperty("ProjectImportClock", hidden)?.SetValue(vm, clock);
            var settings = vm.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            var source = new ProviderInstanceInfo("fixture", ProviderDriverKind.Claude, "Claude", "", false, false, [],
                new ProviderConfiguration(BinaryPath: Path.Combine(providerHome.FullName, "nonexistent"), HomePath: providerHome.FullName));
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { source });
            var view = new ProjectSettingsView { DataContext = settings };
            window = new Window { Width = 980, Height = 820, Content = new ScrollViewer { Content = view } };
            window.Show();
            Pump(150);
            Press(ButtonFor(settings.OpenProjectImportCommand));
            Require(settings.ProjectImportDevice is { Host.Length: 0 }, "the project scans locally");
            var (fresh, distant) = Scan();
            Require(fresh.DataContext is ImportedProjectChoice first && first.Sessions.Count == 3 &&
                first.Sessions.All(session => session.UpdatedAt == now.AddDays(-2) && session.SourceModifiedAt == now.AddDays(-60)) &&
                distant.DataContext is ImportedProjectChoice second && second.Sessions.Count == 3 &&
                second.Sessions.All(session => session.UpdatedAt == now.AddDays(-52) && session.SourceModifiedAt == now.AddDays(-1)),
                "both actual Git candidates are mounted and parser event timestamps are independent of reversed file mtimes");
            Console.WriteLine("Native project import recency preflight: two checked-out repositories and six dated provider session records reached the picker.");
            if (fresh.IsChecked == false && distant.IsChecked == false)
                Console.WriteLine("Native project import recency old outcome: both available repositories start unchecked.");
            Require(fresh.IsChecked == true && distant.IsChecked == false,
                "Native project import recency red: select only the recent repository without hiding the older row.");
            Press(distant);
            Require(distant.IsChecked == true, "the older mounted row accepts an explicit selection");
            clock.Now = now.AddDays(30);
            var (aged, explicitlyPicked) = Scan();
            Require(!ReferenceEquals(fresh.DataContext, aged.DataContext) &&
                !ReferenceEquals(distant.DataContext, explicitlyPicked.DataContext) &&
                aged.IsChecked == false && explicitlyPicked.IsChecked == true,
                "an untouched scanner default ages out but a real user's explicit choice survives the same owned rescan");
            Press(aged);
            Require(aged.IsChecked == true, "an aged-out row may still be deliberately selected");
            var sourceFolder = Path.Combine(providerHome.FullName, "projects", "-recent");
            var withdrawn = Path.Combine(fixture.FullName, "withdrawn-recent-sessions");
            Directory.Move(sourceFolder, withdrawn);
            ScanRows(1);
            Require(Row(old.FullName).IsChecked == true, "retiring an absent row does not affect an unrelated explicit choice");
            Directory.Move(withdrawn, sourceFolder);
            var (returned, remaining) = Scan();
            Require(returned.IsChecked == false && remaining.IsChecked == true,
                "a returned aged-out row gets a new default instead of its retired explicit choice");
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(reopened.ReadProjectLocations().Count == 1 &&
                reopened.ReadProjectLocations()["inbox"] == fixture.FullName &&
                reopened.ListThreads() is [{ Turns.Count: 0, ImportedConversation: null }] &&
                vm.ActiveThread?.ThreadId == inbox.ThreadId &&
                reopened.ReadComposerQueue().Count == 0,
                "scanning and checking never import a row, navigate, or dispatch a turn");
            Console.WriteLine("Native project import recent defaults: real scan, exact dates, older choice remains available and explicit picks survive rescan.");

            (CheckBox Fresh, CheckBox Distant) Scan()
            {
                ScanRows(2);
                return (Row(recent.FullName), Row(old.FullName));
            }
            void ScanRows(int expected)
            {
                Press(ButtonFor(settings.ScanImportProjectsCommand));
                WaitFor(() => !settings.IsProjectImportBusy && settings.ImportProjectChoices.Count == expected &&
                    Rows().Length == expected, "the freshly scanned project rows are mounted");
            }
            CheckBox[] Rows() => view.GetVisualDescendants().OfType<CheckBox>().Where(check =>
                check.IsEffectivelyVisible && check.DataContext is ImportedProjectChoice).ToArray();
            CheckBox Row(string path) => Rows().Single(row => ((ImportedProjectChoice)row.DataContext!).Location == path);
            Button ButtonFor(ICommand command) => view.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));
            void Press(Button button)
            {
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 &&
                    window.InputHitTest(Center(button, window)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "the project import control owns its hit point");
                Click(window, button);
            }
            void WriteSessions(string name, string cwd, DateTimeOffset timestamp, DateTimeOffset fileTime)
            {
                var directory = providerHome.CreateSubdirectory(Path.Combine("projects", "-" + name));
                for (var i = 0; i < 3; i++)
                {
                    var path = Path.Combine(directory.FullName, $"session-{name}-{i}.jsonl");
                    File.WriteAllText(path, JsonSerializer.Serialize(new
                    {
                        type = "user", cwd, sessionId = $"{name}-{i}", timestamp,
                        message = new { content = $"request-{name}-{i}" }
                    }) + "\n");
                    File.SetLastWriteTimeUtc(path, fileTime.UtcDateTime);
                }
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("HOME", oldHome);
            Environment.SetEnvironmentVariable("TMPDIR", oldTemp);
            fixture.Delete(recursive: true);
        }

        static void InitGit(DirectoryInfo root)
        {
            var git = new ProcessStartInfo("git") { WorkingDirectory = root.FullName, UseShellExecute = false,
                RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var argument in new[] { "init", "--quiet", "--template=" }) git.ArgumentList.Add(argument);
            git.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            git.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            using var process = Process.Start(git)!;
            if (!process.WaitForExit(5000))
            {
                process.Kill();
                process.WaitForExit();
                throw new InvalidOperationException("The isolated local git init exceeded the fixture timeout.");
            }
            Require(process.ExitCode == 0 && File.Exists(Path.Combine(root.FullName, ".git", "HEAD")),
                "the fixture really initialized an ordinary Git repository");
        }
    }
}
