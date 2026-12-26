using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen WorkspaceFolders.test.ts:91 explicitly distinguishes a literal
    // " notes" directory, "notes", "notes " and "trailing /" inputs.
    internal static void NativeCodeWorkspaceRawPath()
    {
        Require(OperatingSystem.IsLinux() && ProjectContentSearch.IsSupported,
            "actual Linux workspace metadata mode is installed");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var fixture = new TempInspectorFindDirectory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var root = fixture.Root.CreateSubdirectory("workspace").FullName;
        var intended = Directory.CreateDirectory(Path.Combine(root, " notes")).FullName;
        var ordinary = Directory.CreateDirectory(Path.Combine(root, "notes")).FullName;
        var trailing = Directory.CreateDirectory(Path.Combine(root, "notes ")).FullName;
        var trailingSlash = Directory.CreateDirectory(Path.Combine(root, "trailing ")).FullName;
        var manual = Directory.CreateDirectory(Path.Combine(root, "manual")).FullName;
        var outside = fixture.Root.CreateSubdirectory("outside").FullName;
        var api = Directory.CreateDirectory(Path.Combine(root, "api")).FullName;
        var deepRepo = Directory.CreateDirectory(Path.Combine(root, " nested", "deep", "repo")).FullName;
        var oldDeepAlias = Path.Combine(root, "nested", "deep", "repo");
        var leafAlias = Path.Combine(root, " outward");
        var intermediateAlias = Path.Combine(root, " linked");
        var ordinaryOutward = Directory.CreateDirectory(Path.Combine(root, "outward")).FullName;
        var ordinaryLinked = Directory.CreateDirectory(Path.Combine(root, "linked", "child")).FullName;
        var outsideChild = Directory.CreateDirectory(Path.Combine(outside, "child")).FullName;
        File.WriteAllText(Path.Combine(outsideChild, "unchanged.txt"), "Outside fixture");
        Directory.CreateSymbolicLink(leafAlias, outside);
        Directory.CreateSymbolicLink(intermediateAlias, outside);
        foreach (var repo in new[] { api, deepRepo })
        {
            var init = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "git", ["init", "-qb", "main"], deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_TERMINAL_PROMPT"] = "0" }))
                .WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            Require(init.ExitCode == 0, "actual ordinary repository independently initialized");
        }
        // Give the real distinct folders independent bytes. The workspace
        // projection may classify the names, but it must never edit contents.
        foreach (var (path, marker) in new[] { (intended, "Leading"), (ordinary, "Ordinary"),
                     (trailing, "Trailing"), (trailingSlash, "Trailing slash") })
            File.WriteAllText(Path.Combine(path, "owner.txt"), marker);
        const string declaration = """
            {
              "folders": [
                {"path":" notes","name":"Intended"},
                {"path":"notes ","name":"TrailingSpace"},
                {"path":"notes"},
                {"path":"trailing /","name":"TrailingSlash"},
                {"path":"manual","name":"Don't replace explicit tracking"},
                {"path":"../outside","name":"External passive reference"},
                {"path":" outward","name":"Must not list outward leaf"},
                {"path":" linked/child","name":"Must not traverse outward ancestor"},
                {"path":" nested/deep/repo","name":"Nested literal repository"},
              ]
            }
            """;
        var workspaceFile = Path.Combine(root, "team.code-workspace");
        File.WriteAllText(workspaceFile, declaration);
        const string project = "workspace-raw-path";
        const string draft = "Keep the unsent workspace folder draft.";
        // Manual configuration still accepts text-entry trimming. Existing
        // user tracking must not be reinterpreted as a workspace literal.
        var configuration = new ProjectConfiguration
            { Folders = [new TrackedProjectFolder(" " + manual + " ", "Explicit manual")] };
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
            ("project.location:" + project, root),
            (ProjectConfiguration.SettingKey(project), configuration.Serialize())]);
        var thread = store.CreateThread(project, "Fixture", "Literal workspace path", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var settings = vm.Settings;
        var view = new ProjectSettingsView { DataContext = settings };
        var window = new Window { Width = 980, Height = 1040, Content = new ScrollViewer { Content = view } };
        try
        {
            window.Show();
            settings.SelectedProject = vm.Projects.Single(row => row.Id == project);
            WaitFor(() => Label(ordinary) is not null && Label(api) is not null && Label(manual) is not null,
                "actual mounted native workspace rows, independent repository and manually tracked root");
            Require(new[] { intended, ordinary, trailing, trailingSlash }.Distinct(StringComparer.Ordinal).Count() == 4 &&
                Directory.Exists(intended) && Directory.Exists(ordinary) && Directory.Exists(trailing) && Directory.Exists(trailingSlash) &&
                File.ReadAllText(Path.Combine(intended, "owner.txt")) == "Leading" &&
                File.ReadAllText(Path.Combine(ordinary, "owner.txt")) == "Ordinary" &&
                File.ReadAllText(Path.Combine(trailing, "owner.txt")) == "Trailing" &&
                File.ReadAllText(Path.Combine(trailingSlash, "owner.txt")) == "Trailing slash" &&
                ProjectWorkspace.ResolveFolder(root, " " + manual + " ") == manual &&
                File.ReadAllText(workspaceFile) == declaration && ProjectWorkspace.IsRepository(deepRepo) &&
                new DirectoryInfo(leafAlias).LinkTarget == outside &&
                new DirectoryInfo(intermediateAlias).LinkTarget == outside &&
                Directory.Exists(ordinaryOutward) && Directory.Exists(ordinaryLinked) &&
                File.ReadAllText(Path.Combine(outsideChild, "unchanged.txt")) == "Outside fixture",
                "distinct real literal paths, outward aliases, nested repo and previous manual resolver independently observed");
            Console.WriteLine("native code workspace raw path preflight: distinct literal space directories, actual mounted ordinary and manual rows.");
            var paths = settings.ProjectFolders.Select(row => row.Folder.Path).ToHashSet(StringComparer.Ordinal);
            if (paths.SetEquals([ordinary, trailingSlash, manual, outside, api, ordinaryOutward, ordinaryLinked, oldDeepAlias]) &&
                Row(ordinary).Folder.Name == "Intended" && Label(intended) is null && Label(trailingSlash) is not null)
            {
                Console.WriteLine("native code workspace raw path red: trimming aliases the leading-space folder to a different ordinary directory.");
                throw new InvalidOperationException("workspace raw path must not label the wrong real sibling");
            }
            Require(paths.SetEquals([intended, ordinary, manual, outside, api, deepRepo]) &&
                Label(intended) is { IsEffectivelyVisible: true } && Label(ordinary) is { IsEffectivelyVisible: true } &&
                Label(deepRepo) is not null && Label(leafAlias) is null &&
                Label(Path.Combine(intermediateAlias, "child")) is null &&
                Label(ordinaryOutward) is null && Label(ordinaryLinked) is null &&
                Label(trailing) is null && Label(trailingSlash) is null,
                "actual literal leading and ordinary entries visible distinctly; trailing-space paths never offered");
            Require(Row(intended).Folder is { Name: "Intended", Source: "workspace", Exists: true, IsRepository: false } &&
                Row(ordinary).Folder is { Name: "notes", Source: "workspace", Exists: true, IsRepository: false } &&
                Row(intended).CanTrack && Row(ordinary).CanTrack &&
                !Row(intended).CanConfigureWorktree && !Row(ordinary).CanConfigureWorktree &&
                Row(manual).Folder is { Name: "Explicit manual", Source: "tracked" } &&
                Row(outside).Folder is { Name: "External passive reference", Source: "workspace" } &&
                Row(outside).CanTrack && !Row(outside).CanConfigureWorktree &&
                Row(api).Folder is { Source: "detected", IsRepository: true } &&
                Row(deepRepo).Folder is { Name: "Nested literal repository", Source: "workspace", Exists: true, IsRepository: true } &&
                Row(deepRepo).CanTrack && !Row(deepRepo).CanConfigureWorktree,
                "passive ordinary and repository dispositions attach to exact intended paths, manual/outside/detected unchanged");

            // The chosen root spelling is allowed to be an alias; only names
            // beneath that root require ordinary pinned directory components.
            var rootAlias = Path.Combine(fixture.Root.FullName, "chosen-root-alias");
            Directory.CreateSymbolicLink(rootAlias, root);
            var aliasRows = ProjectWorkspace.ListFolders(rootAlias, new ProjectConfiguration(), null);
            Require(aliasRows.Any(row => row.Path == Path.Combine(rootAlias, " notes") &&
                        row is { Name: "Intended", Source: "workspace", IsRepository: false, Exists: true }) &&
                    aliasRows.Any(row => row.Path == Path.Combine(rootAlias, " nested", "deep", "repo") &&
                        row is { Name: "Nested literal repository", Source: "workspace", IsRepository: true, Exists: true }) &&
                    aliasRows.Any(row => row.Path == outside && row.Source == "workspace") &&
                    aliasRows.All(row => row.Path != Path.Combine(rootAlias, " outward") &&
                        row.Path != Path.Combine(rootAlias, " linked", "child")) &&
                    new DirectoryInfo(rootAlias).LinkTarget == root,
                "chosen root alias supported, outward leaf and intermediate links refused while ordinary passive outside retained");
            Console.WriteLine("native code workspace raw path descriptor boundary: actual nested repo and chosen root alias accepted, outward leaf and intermediate aliases refused.");
            // Exercise both narrow observer layers directly, not merely the
            // workspace caller that already filters outer whitespace. The
            // corresponding directories really exist and are not symlinks.
            var observer = typeof(ProjectContentSearch).GetMethod("ObserveLeadingWorkspaceFolderAsync",
                BindingFlags.Static | BindingFlags.NonPublic);
            Require(observer is not null, "actual final managed metadata observer is present");
            foreach (var suffix in new[] { " ", "\t", "\u00a0", "\u1680", "\u2003", "\u2028", "\u202f", "\u205f", "\u3000" })
            {
                var relative = " direct-terminal" + suffix;
                var real = Directory.CreateDirectory(Path.Combine(root, relative)).FullName;
                Require(Directory.Exists(real), "actual terminal-whitespace fixture directory exists");
                Require(ManagedObservation(relative) is null && NativeObservation(relative) == 9,
                    "direct managed and native observer refuse terminal Unicode whitespace without data");
            }
            const string internalSpace = " internal /leaf";
            Directory.CreateDirectory(Path.Combine(root, internalSpace));
            Require(ManagedObservation(internalSpace) == false && NativeObservation(internalSpace) == 0,
                "internal component trailing space remains a valid ordinary descriptor route");
            Console.WriteLine("native code workspace raw path observer allowlist: terminal Unicode whitespace refused in both layers, internal component space accepted.");

            bool? ManagedObservation(string relative) =>
                ((Task<bool?>)observer!.Invoke(null, [root, relative, deadline.Token])!)
                    .WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            int NativeObservation(string relative)
            {
                var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "libercode-workspace-search"))
                    { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var arg in new[] { "--observe-workspace-leading-space-folder", root, relative })
                    start.ArgumentList.Add(arg);
                var result = Task.Run(() => ProjectMachine.RunProcessAsync(start, null, deadline.Token))
                    .WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
                Require(result.StdOut.Length == 0, "narrow native observer returns only a disposition, never data or path");
                return result.ExitCode;
            }
            // No Track action is invoked: these are passive names, not new
            // provider/worktree authority or persisted tracking decisions.
            using var cold = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(cold.ReadSetting(ProjectConfiguration.SettingKey(project)) == configuration.Serialize() &&
                cold.ReadProjectLocations()[project] == root &&
                cold.ReadComposerDraft(thread.ThreadId) == draft && cold.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                vm.ActiveThread?.ThreadId == thread.ThreadId && File.ReadAllText(workspaceFile) == declaration &&
                File.ReadAllText(Path.Combine(intended, "owner.txt")) == "Leading" &&
                File.ReadAllText(Path.Combine(ordinary, "owner.txt")) == "Ordinary" &&
                File.ReadAllText(Path.Combine(trailing, "owner.txt")) == "Trailing" &&
                File.ReadAllText(Path.Combine(trailingSlash, "owner.txt")) == "Trailing slash" &&
                new DirectoryInfo(leafAlias).LinkTarget == outside && new DirectoryInfo(intermediateAlias).LinkTarget == outside &&
                File.ReadAllText(Path.Combine(outsideChild, "unchanged.txt")) == "Outside fixture",
                "independent cold SQLite, distinct real file bytes and outward links unchanged");
            Console.WriteLine("native code workspace raw path accepted: leading-space literal and ordinary sibling distinct, trailing/outward aliases omitted, passive labels and tracking intact.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        ProjectFolderRow Row(string path) => settings.ProjectFolders.Single(row => row.Folder.Path == path);
        TextBlock? Label(string path) => view.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(text =>
            text.IsEffectivelyVisible && text.Bounds.Height > 0 && text.DataContext is ProjectFolderRow row &&
            row.Folder.Path == path && text.Text == path);
    }
}
