using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectImportGroupingBoundaries()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-import-group-boundaries-");
        var oldHome = Environment.GetEnvironmentVariable("HOME");
        var oldTemp = Environment.GetEnvironmentVariable("TMPDIR");
        Window? window = null;
        MainWindowViewModel? workspace = null;
        try
        {
            var home = fixture.CreateSubdirectory("home");
            var temp = home.CreateSubdirectory("temporary");
            var providerHome = fixture.CreateSubdirectory("claude");
            Environment.SetEnvironmentVariable("HOME", home.FullName);
            Environment.SetEnvironmentVariable("TMPDIR", temp.FullName);
            Require(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) == home.FullName &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "",
                "isolated local home, no update or Git transport");
            const string origin = "https://example.invalid/team/shared.git";
            var first = Candidate("first", "[remote \"origin\"]\nurl = " + origin);
            var second = Candidate("second", "[remote \"origin\"]\nurl = https://example.invalid:443/team/shared.git");
            var ambiguous = Candidate("ambiguous", "[remote \"origin\"]\nurl = " + origin + "\nurl = " + origin);
            var outside = Path.Combine(fixture.FullName, "outside-config");
            File.WriteAllText(outside, "[remote \"origin\"]\nurl = " + origin);
            var linked = Candidate("linked", "");
            var config = Path.Combine(linked, ".git", "config");
            File.Delete(config); File.CreateSymbolicLink(config, outside);
            var database = Path.Combine(fixture.FullName, "desktop.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
                ("project.location:inbox", fixture.FullName)]);
            var inbox = store.CreateThread("inbox", "Fixture", "Inbox", Selection);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = inbox };
            var settings = vm.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            var source = new ProviderInstanceInfo("fixture", ProviderDriverKind.Claude, "Claude", "", false, false, [],
                new ProviderConfiguration(BinaryPath: Path.Combine(providerHome.FullName, "nonexistent"), HomePath: providerHome.FullName));
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { source });
            var view = new ProjectSettingsView { DataContext = settings };
            window = new Window { Width = 980, Height = 820, Content = new ScrollViewer { Content = view } };
            window.Show(); Pump(150);
            Press(ButtonFor(settings.OpenProjectImportCommand));
            Require(settings.ProjectImportDevice is { Host.Length: 0 } && settings.ImportProjectChoices.Count == 0 &&
                view.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                    (text.Text?.Contains("不会联系远端", StringComparison.Ordinal) == true ||
                     text.Text?.Contains("without contacting remotes", StringComparison.Ordinal) == true)),
                "local origin scope is explicitly visible before any scan");
            var scan = ButtonFor(settings.ScanImportProjectsCommand);
            Require(scan.Content is string caption && (caption.Contains("本机仓库来源", StringComparison.Ordinal) ||
                caption.Contains("local repository origins", StringComparison.Ordinal)), "the actual scan button describes the metadata scope");
            Press(scan);
            WaitFor(() => !settings.IsProjectImportBusy && settings.ImportProjectChoices.Count == 4 &&
                Groups().Length == 4 && settings.ImportProjectChoices.All(row => !row.IsSelected),
                "the four independent roots remain unselected despite ambiguous or equal-looking metadata");
            var groups = Groups();
            var leaves = groups.Select(group => group.GetVisualDescendants().OfType<CheckBox>().Single(row =>
                row.IsEffectivelyVisible && row.DataContext is ImportedProjectChoice)).ToArray();
            Require(leaves.Select(row => ((ImportedProjectChoice)row.DataContext!).Location).ToHashSet(StringComparer.Ordinal)
                .SetEquals([first, second, ambiguous, linked]) &&
                groups.Count(group => group.Header is string text && text.StartsWith("example.invalid/team/shared · ", StringComparison.Ordinal)) == 2,
                "equal display labels with distinct literal origin stay separate, and rejected config leaves are not lost");
            Press(leaves.Single(row => ((ImportedProjectChoice)row.DataContext!).Location == linked));
            Require(settings.ImportProjectChoices.Count(row => row.IsSelected) == 1 &&
                settings.ImportProjectChoices.Single(row => row.IsSelected).Location == linked,
                "rejected metadata does not prevent the exact manually selected candidate");
            PressNativeProjectImportClose(window, ButtonFor(settings.CloseProjectImportCommand));
            Require(!settings.IsProjectImportOpen && File.ReadAllText(outside) == "[remote \"origin\"]\nurl = " + origin &&
                store.ReadProjectLocations().Count == 1 && store.ReadProjectLocations()["inbox"] == fixture.FullName &&
                store.ListThreads() is [{ Turns.Count: 0, ImportedConversation: null }] && store.ReadComposerQueue().Count == 0,
                "actual close does not register, import, change outside config bytes or send");
            Console.WriteLine("Native project import grouping boundaries: explicit local scope, exact endpoint distinction, rejected linked/ambiguous metadata retained, physical Cancel.");

            string Candidate(string name, string content)
            {
                var root = fixture.CreateSubdirectory(name);
                var git = root.CreateSubdirectory(".git");
                git.CreateSubdirectory("objects"); git.CreateSubdirectory("refs");
                File.WriteAllText(Path.Combine(git.FullName, "HEAD"), "ref: refs/heads/main\n");
                File.WriteAllText(Path.Combine(git.FullName, "config"), content);
                var sessions = providerHome.CreateSubdirectory(Path.Combine("projects", "-" + name));
                File.WriteAllText(Path.Combine(sessions.FullName, "session-" + name + ".jsonl"),
                    JsonSerializer.Serialize(new { type = "user", cwd = root.FullName, sessionId = name,
                        timestamp = DateTimeOffset.UtcNow.AddDays(-45), message = new { content = "fixture" } }) + "\n");
                return root.FullName;
            }
            Expander[] Groups() => view.GetVisualDescendants().OfType<Expander>().Where(row =>
                row.IsEffectivelyVisible && row.Classes.Contains("projectImportGroup")).ToArray();
            Button ButtonFor(ICommand command) => view.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));
            void Press(Button button)
            {
                button.BringIntoView(); Pump(100);
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    window.InputHitTest(Center(button, window)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "native import control owns pointer");
                Click(window, button);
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
    }
    // The compact ghost Close button need not own its geometric center on all
    // themes, and the nested picker may have scrolled its enclosing view.
    // Locate a real hit inside the exact command-bound native button, scroll
    // physically if needed, then click once. Never invoke the command/set state.
    private static void PressNativeProjectImportClose(Window window, Button close)
    {
        close.BringIntoView();
        Pump(100);
        Point? hit = null;
        DescribeClose("after BringIntoView");
        for (var attempt = 0; attempt < 8; attempt++)
        {
            hit = Hit();
            if (hit is not null) break;
            // Wheel the actual outer viewport, beyond the inner list. This
            // lets the user-visible section header return after list scrolling.
            window.MouseWheel(new Point(24, Math.Max(24, window.Bounds.Height - 28)), new Vector(0, 8), default);
            Pump(100);
        }
        DescribeClose("after physical wheel");
        WaitFor(() => (hit = Hit()) is not null, "the exact native Close button owns a physical hit after scrolling");
        var point = hit!.Value;
        Console.WriteLine($"Native import Close actual hit: {point.X:F1},{point.Y:F1}");
        window.MouseMove(point);
        Pump(60);
        Require(Owns(point), "the actual Close still owns the exact pointer immediately before activation");
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Pump(120);

        void DescribeClose(string phase)
        {
            var center = close.TranslatePoint(new Point(close.Bounds.Width / 2, close.Bounds.Height / 2), window);
            var centerHit = center is { } at ? window.InputHitTest(at)?.GetType().Name ?? "none" : "untranslated";
            var outer = window.Content as ScrollViewer;
            Console.WriteLine($"Native import Close {phase}: bounds={close.Bounds}, center={center}, window={window.Bounds}, outerOffset={outer?.Offset}, centerHit={centerHit}");
        }
        bool Owns(Point point) => window.InputHitTest(point) is Visual actual &&
            (ReferenceEquals(actual, close) || close.IsVisualAncestorOf(actual));
        Point? Hit()
        {
            if (!close.IsEffectivelyVisible || !close.IsEffectivelyEnabled ||
                close.Bounds.Width <= 0 || close.Bounds.Height <= 0) return null;
            foreach (var y in new[] { .5, .25, .75, .15, .85 })
                foreach (var x in new[] { .5, .25, .75, .15, .85 })
                    if (close.TranslatePoint(new Point(close.Bounds.Width * x, close.Bounds.Height * y), window) is { } at &&
                        at.X >= 0 && at.X < window.Bounds.Width && at.Y >= 0 && at.Y < window.Bounds.Height &&
                        Owns(at)) return at;
            return null;
        }
    }

}
