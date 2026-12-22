using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen projectImport.logic.test.ts:49: grouping is presentation only.
    // User explicitly scans synthetic local history; never imports or connects.
    internal static void NativeProjectImportGrouping()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var now = DateTimeOffset.UtcNow;
        var fixture = Directory.CreateTempSubdirectory("native-project-import-groups-");
        var oldHome = Environment.GetEnvironmentVariable("HOME");
        var oldTemp = Environment.GetEnvironmentVariable("TMPDIR");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var home = fixture.CreateSubdirectory("home");
            var temp = home.CreateSubdirectory("temporary");
            var providerHome = fixture.CreateSubdirectory("claude");
            Environment.SetEnvironmentVariable("HOME", home.FullName);
            Environment.SetEnvironmentVariable("TMPDIR", temp.FullName);
            Require(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) == home.FullName,
                "the actual scanner is limited to its isolated fixture home");
            var newest = Candidate("fleet", "https://example.invalid/team/fleet.git", 4, 40);
            var sharedA = Candidate("shared-a", "https://example.invalid/team/shared.git", 3, 41);
            var sharedB = Candidate("shared-b", "https://example.invalid/team/shared.git", 2, 50);
            var local = Candidate("local-only", null, 1, 60);
            var notes = Candidate("notes", null, 1, 20, git: false);
            string[] roots = [newest, sharedA, sharedB, local, notes];
            var database = Path.Combine(fixture.FullName, "desktop.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
                ("project.location:inbox", fixture.FullName)]);
            var inbox = store.CreateThread("inbox", "Fixture", "Inbox", Selection);
            Require(store.ReadSetting("providers.enableUpdateChecks") == "false" &&
                store.ReadSetting("providers.configured") == "[]" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "",
                "provider and application update checks are disabled, with no Git transport, before constructing the native view model");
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
            Press(ButtonFor(settings.OpenProjectImportCommand));
            Require(settings.ProjectImportDevice is { Host.Length: 0 } && settings.ImportProjectChoices.Count == 0,
                "opening the local import picker has not scanned history");
            Press(ButtonFor(settings.ScanImportProjectsCommand));
            WaitFor(() => !settings.IsProjectImportBusy && settings.ImportProjectChoices.Count == 5 &&
                new[] { newest, sharedA, sharedB, local }.All(path => Rows(view).Any(row => Choice(row).Location == path)),
                "the explicit local scan mounts four repository leaves and discovers the non-Git folder");
            Require(settings.ImportProjectChoices.Select(row => row.Location).ToHashSet(StringComparer.Ordinal).SetEquals(roots) &&
                settings.ImportProjectChoices.Select(row => row.Sessions.Count).Order().SequenceEqual([1, 1, 2, 3, 4]) &&
                settings.ImportProjectChoices.All(row => !row.IsSelected),
                "the five independent actual candidate paths, eleven dated sessions and no default selections are intact");
            Retained();
            Console.WriteLine("Native project import grouping preflight: explicit local scan of four real Git roots and one ordinary folder; eleven actual parser sessions; no selections or imports.");
            var groups = Groups();
            if (groups.Length == 0 && Rows(view).Length == 5)
                Console.WriteLine("Native project import grouping old outcome: all five paths are a flat list, including the non-Git folder.");
            Require(groups.Length == 4, "Native project import grouping red: the picker must group same-origin clones, retain independent Git roots, and fold other folders.");
            Require(Headers(groups).SequenceEqual(["example.invalid/team/fleet", "example.invalid/team/shared", "local-only", "other"]),
                "repositories are ordered by latest event time, other folders last, and safe origin keys identify the groups");
            Require(CountHeader(groups[0], 4) && CountHeader(groups[1], 5) && CountHeader(groups[2], 1) && CountHeader(groups[3], 1),
                "mounted headers disclose summed session counts for the actual independent leaves");
            Require(Rows(groups[0]).Select(row => Choice(row).Location).SequenceEqual([newest]) &&
                Rows(groups[1]).Select(row => Choice(row).Location).SequenceEqual([sharedA, sharedB]) &&
                Rows(groups[2]).Select(row => Choice(row).Location).SequenceEqual([local]),
                "equal safe origin groups only those individual paths, retaining newest-before-older within the group");
            Require(!groups[3].IsExpanded && !Rows(view).Any(row => Choice(row).Location == notes),
                "the non-Git folder is initially folded, not lost or selected");
            var first = Rows(groups[1]).Single(row => Choice(row).Location == sharedA);
            var second = Rows(groups[1]).Single(row => Choice(row).Location == sharedB);
            Press(first);
            Require(Choice(first).IsSelected && first.IsChecked == true && !Choice(second).IsSelected && second.IsChecked == false,
                "selecting one clone never selects the other same-origin clone");
            Press(second);
            Require(Choice(second).IsSelected && Choice(first).IsSelected,
                "both exact paths can be selected independently");
            var other = groups[3];
            other.BringIntoView();
            Pump(100);
            // The theme owns its template-part names. Only the collapsed
            // group's visible non-leaf disclosure can be clicked here.
            WaitFor(() => Header() is not null, "the actual Other disclosure header is mounted");
            Press(Header()!);
            ToggleButton? Header() => other.GetVisualDescendants().OfType<ToggleButton>().SingleOrDefault(button =>
                button is not CheckBox && button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                button.Bounds.Width > 0 && button.Bounds.Height > 0);
            WaitFor(() => other.IsExpanded && Rows(other).Any(row => Choice(row).Location == notes),
                "physical group expansion exposes the existing non-Git leaf");
            var note = Rows(other).Single(row => Choice(row).Location == notes);
            Press(note);
            Require(Choice(note).IsSelected && settings.ImportProjectChoices.Where(row => row.IsSelected)
                .Select(row => row.Location).ToHashSet(StringComparer.Ordinal).SetEquals([sharedA, sharedB, notes]),
                "expanded other folders remain independently selectable without hidden sibling changes");
            PressNativeProjectImportClose(window, ButtonFor(settings.CloseProjectImportCommand));
            Require(!settings.IsProjectImportOpen, "the actual close action cancels the picker without importing");
            Retained();
            Console.WriteLine("Native project import grouping: safe origin groups, sorted counts, independent local leaves, Other expansion and Cancel without registration.");

            Expander[] Groups() => view.GetVisualDescendants().OfType<Expander>().Where(expander =>
                expander.IsEffectivelyVisible && expander.Classes.Contains("projectImportGroup")).ToArray();
            static string[] Headers(Expander[] groupRows) => groupRows.Select(expander =>
                expander.Classes.Contains("projectImportOther") ? "other" :
                (expander.Header as string ?? "").Split(" · ", StringSplitOptions.None)[0]).ToArray();
            static bool CountHeader(Expander expander, int count) =>
                expander.Header is string text &&
                (text.EndsWith($" · {count} conversations", StringComparison.Ordinal) ||
                 text.EndsWith($" · {count} 个会话", StringComparison.Ordinal));
            static CheckBox[] Rows(Visual scope) => scope.GetVisualDescendants().OfType<CheckBox>()
                .Where(row => row.IsEffectivelyVisible && row.DataContext is ImportedProjectChoice).ToArray();
            static ImportedProjectChoice Choice(CheckBox row) => (ImportedProjectChoice)row.DataContext!;
            Button ButtonFor(ICommand command) => view.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));
            void Press(Button button)
            {
                button.BringIntoView();
                Pump(100);
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 &&
                    window.InputHitTest(Center(button, window)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "the actual import picker control owns its hit point");
                Click(window, button);
            }
            void Retained()
            {
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                Require(reopened.ReadProjectLocations().Count == 1 &&
                    reopened.ReadProjectLocations()["inbox"] == fixture.FullName &&
                    reopened.ListThreads() is [{ Turns.Count: 0, ImportedConversation: null }] &&
                    vm.ActiveThread?.ThreadId == inbox.ThreadId && reopened.ReadComposerQueue().Count == 0,
                    "grouping, selecting, and cancelling never register projects, import histories, change navigation or send turns");
            }
            string Candidate(string name, string? origin, int count, int days, bool git = true)
            {
                var root = fixture.CreateSubdirectory(name);
                if (git)
                {
                    Git(root, "init", "--quiet", "--template=");
                    if (origin is not null) Git(root, "config", "--local", "remote.origin.url", origin);
                }
                var directory = providerHome.CreateSubdirectory(Path.Combine("projects", "-" + name));
                for (var i = 0; i < count; i++)
                    File.WriteAllText(Path.Combine(directory.FullName, $"session-{name}-{i}.jsonl"),
                        JsonSerializer.Serialize(new { type = "user", cwd = root.FullName, sessionId = $"{name}-{i}",
                            timestamp = now.AddDays(-days), message = new { content = $"request-{name}-{i}" } }) + "\n");
                return root.FullName;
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

        static void Git(DirectoryInfo root, params string[] arguments)
        {
            var git = new ProcessStartInfo("git") { WorkingDirectory = root.FullName, UseShellExecute = false,
                RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var argument in arguments) git.ArgumentList.Add(argument);
            foreach (var key in git.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.Ordinal)).ToArray())
                git.Environment.Remove(key);
            git.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            git.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
            git.Environment["GIT_ALLOW_PROTOCOL"] = "";
            git.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var process = Process.Start(git)!;
            if (!process.WaitForExit(5000))
            {
                process.Kill();
                process.WaitForExit();
                throw new InvalidOperationException("The isolated local Git metadata fixture timed out.");
            }
            Require(process.ExitCode == 0 && File.Exists(Path.Combine(root.FullName, ".git", "HEAD")),
                "the actual fixture Git metadata is present without contacting any remote");
        }
    }
}
