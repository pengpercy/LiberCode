using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen WorkspaceFolders.test.ts:319. A real FIFO at each exact name,
    // no supplier and a genuine detected child repository. A nonblocking
    // fixture writer can release the old blocking read without a hung gate.
    internal static void NativeProjectConfigFifo()
    {
        Require(OperatingSystem.IsLinux() && ProjectContentSearch.IsSupported,
            "the exact native fixture uses the installed Linux descriptor helper");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const int configCap = 128 * 1024;
        using var fixture = new TempInspectorFindDirectory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var root = fixture.Root.CreateSubdirectory("fifo-workspace").FullName;
        var normal = fixture.Root.CreateSubdirectory("ordinary-workspace").FullName;
        var external = fixture.Root.CreateSubdirectory("outside").FullName;
        var fifo = Path.Combine(root, "t3.json");
        var modules = Path.Combine(root, ".gitmodules");
        var api = InitChild(root, "api");
        var ordinaryApi = InitChild(normal, "api");
        var ordinaryIgnored = InitChild(normal, "ignored");
        Require(ProjectConfigFixtureMkfifo(fifo, 384) == 0 && ProjectConfigFixtureMkfifo(modules, 384) == 0 &&
            Kind(fifo) == "fifo" && Kind(modules) == "fifo",
            "both exact fixture configuration paths are real FIFOs without writers");
        Require(ProjectWorkspace.IsRepository(api) && !ProjectWorkspace.IsRepository(root),
            "real ordinary nonrepo workspace has a detected child repository");
        Console.WriteLine("native project config FIFO preflight: exact t3.json and .gitmodules FIFO names, real local child, no writer.");

        var skipped = ReadWithoutOpeningFifo(root, fifo, oldWitness: true);
        Require(skipped.File is null && skipped.Error is null && Kind(fifo) == "fifo" && Kind(modules) == "fifo",
            "special config is skipped without opening either named pipe or inventing an error");
        var discovered = ProjectWorkspace.ListFolders(root, new ProjectConfiguration(), skipped.File);
        Require(discovered is [{ Path: var discoveredPath, IsRepository: true }] && discoveredPath == api,
            "the real local folder discovery returns only the detected child despite both FIFOs");

        // Normal local configuration retains the historical byte limit and
        // encoding behavior. In particular a 128 KiB UTF-8 BOM file is not
        // forced through the unrelated 64 KiB content search cap.
        const string valid = "{\"ignoreRepositories\":[\"ignored\"]}";
        var normalConfig = Path.Combine(normal, "t3.json");
        var bom = Encoding.UTF8.GetPreamble();
        Require(bom.Length == 3 && bom.AsSpan().SequenceEqual(new byte[] { 0xef, 0xbb, 0xbf }), "actual UTF-8 BOM fixture");
        var body = Encoding.UTF8.GetBytes(valid);
        var equalCap = new byte[configCap];
        equalCap.AsSpan().Fill((byte)' ');
        bom.CopyTo(equalCap, 0);
        body.CopyTo(equalCap, bom.Length);
        File.WriteAllBytes(normalConfig, equalCap);
        var ordinary = ProjectFileResult.Read(normal);
        Require(ordinary.Error is null && ordinary.File?.IgnoreRepositories is ["ignored"] &&
            ProjectWorkspace.ListFolders(normal, new ProjectConfiguration(), ordinary.File)
                .Select(folder => folder.Path).SequenceEqual([ordinaryApi]),
            "ordinary config at exact historical byte cap parses and still filters the named repository");
        File.WriteAllBytes(normalConfig, [.. equalCap, (byte)' ']);
        var oversized = ProjectFileResult.Read(normal);
        Require(oversized.File is null && oversized.Error == "t3.json exceeds 128 KB.",
            "one byte over the existing cap is refused before a read");
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(valid)).ToArray();
        File.WriteAllBytes(normalConfig, utf16);
        var encoded = ProjectFileResult.Read(normal);
        Require(encoded.Error is null && encoded.File?.IgnoreRepositories is ["ignored"],
            "ordinary UTF-16 BOM retains StreamReader configuration behavior");
        File.WriteAllBytes(normalConfig, equalCap);

        // Existing ordinary config compatibility: a selected root alias,
        // a stable regular hardlink and an unambiguous in-root relative
        // config link are all readable without opening outward targets.
        var rootAlias = Path.Combine(fixture.Root.FullName, "ordinary-root-alias");
        Directory.CreateSymbolicLink(rootAlias, normal);
        Require(ProjectFileResult.Read(rootAlias).File?.IgnoreRepositories is ["ignored"],
            "the exact explicitly chosen root symlink retains its ordinary config");
        var hardRoot = fixture.Root.CreateSubdirectory("hardlinked-config").FullName;
        var hardConfig = Path.Combine(hardRoot, "t3.json");
        Require(ProjectConfigFixtureLink(normalConfig, hardConfig) == 0 &&
            ProjectFileResult.Read(hardRoot).File?.IgnoreRepositories is ["ignored"] &&
            File.ReadAllBytes(hardConfig).SequenceEqual(equalCap),
            "a stable regular existing hardlink preserves the legacy named config and byte cap");

        var containedRoot = fixture.Root.CreateSubdirectory("contained-config").FullName;
        var containedFolder = Directory.CreateDirectory(Path.Combine(containedRoot, "settings")).FullName;
        var containedConfig = Path.Combine(containedFolder, "config.json");
        File.WriteAllBytes(containedConfig, utf16);
        var containedLink = Path.Combine(containedRoot, "t3.json");
        File.CreateSymbolicLink(containedLink, "./settings/config.json");
        Require(ProjectFileResult.Read(containedRoot).File?.IgnoreRepositories is ["ignored"] &&
            File.ReadAllBytes(containedConfig).SequenceEqual(utf16) &&
            new FileInfo(containedLink).LinkTarget == "./settings/config.json",
            "a simple pinned in-root relative config link still applies normal BOM parsing");

        var externalConfig = Path.Combine(external, "external.json");
        File.WriteAllText(externalConfig, "{\"ignoreRepositories\":[\"api\"]}");
        var linkedRoot = fixture.Root.CreateSubdirectory("outward-config-workspace").FullName;
        var link = Path.Combine(linkedRoot, "t3.json");
        File.CreateSymbolicLink(link, externalConfig);
        RequireRefused(linkedRoot, link, externalConfig);
        File.Delete(link);
        File.CreateSymbolicLink(link, "../outside/external.json");
        RequireRefused(linkedRoot, link, "../outside/external.json");
        var nestedLink = Path.Combine(containedRoot, "another-link");
        File.CreateSymbolicLink(nestedLink, "settings/config.json");
        File.Delete(containedLink);
        File.CreateSymbolicLink(containedLink, "another-link");
        RequireRefused(containedRoot, containedLink, "another-link");
        Require(File.ReadAllText(externalConfig) == "{\"ignoreRepositories\":[\"api\"]}" &&
            ProjectFileResult.Read(external) is { File: null, Error: null },
            "outside payload is unchanged and arbitrary filename is not a configuration");

        // Linked FIFO is observed as a special target, not opened as data.
        var linkedFifoRoot = fixture.Root.CreateSubdirectory("linked-fifo-workspace").FullName;
        var linkedFifo = Path.Combine(linkedFifoRoot, "pipe");
        var linkedFifoName = Path.Combine(linkedFifoRoot, "t3.json");
        Require(ProjectConfigFixtureMkfifo(linkedFifo, 384) == 0 && Kind(linkedFifo) == "fifo",
            "the in-root link fixture owns a real separate FIFO");
        File.CreateSymbolicLink(linkedFifoName, "pipe");
        var linkedSkipped = ReadWithoutOpeningFifo(linkedFifoRoot, linkedFifo, oldWitness: false);
        Require(linkedSkipped is { File: null, Error: null } && Kind(linkedFifo) == "fifo" &&
            new FileInfo(linkedFifoName).LinkTarget == "pipe",
            "configured in-root link to special inode is skipped without opening it");

        // Invoke the actual fixed reader's status and helper-unavailable
        // metadata path after the old red boundary. Reflection allows this
        // same fixture to compile against the old source without inventing
        // a fallback provider or replacing the installed helper binary.
        Require(ReaderStatus("ReadProjectConfigAsync", root) == "Special" &&
            ReaderStatus("ReadProjectConfigAsync", linkedFifoRoot) == "Special" &&
            ReaderStatus("ReadProjectConfigAsync", external) == "Absent" &&
            ReaderStatus("ReadProjectConfigAsync", linkedRoot) == "Refused" &&
            ReaderStatus("ProbeProjectConfigAbsenceAsync", external) == "Absent" &&
            ReaderStatus("ProbeProjectConfigAbsenceAsync", root) == "Unavailable" &&
            ReaderStatus("ProbeProjectConfigAbsenceAsync", linkedFifoRoot) == "Unavailable" &&
            ReaderStatus("ProbeProjectConfigAbsenceAsync", normal) == "Unavailable",
            "actual helper statuses distinguish absent/special/refused and unavailable metadata only");

        void RequireRefused(string owner, string name, string expectedTarget)
        {
            var candidate = ProjectFileResult.Read(owner);
            Require(candidate.File is null && candidate.Error == "Cannot safely resolve t3.json in the project." &&
                new FileInfo(name).LinkTarget == expectedTarget,
                "outward, dotdot or nested symbolic config is explicitly refused, never treated as absence");
        }

        // Actual native Settings reads the same project configuration and
        // displays the real discovered folder while both FIFO names persist.
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        const string project = "fifo-discovery";
        const string normalProject = "ordinary-config";
        store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]"),
            ("project.location:" + project, root), ("project.location:" + normalProject, normal)]);
        var thread = store.CreateThread(project, "Fixture", "FIFO project", Selection);
        var peer = store.CreateThread(normalProject, "Ordinary", "Normal project", Selection);
        store.WriteComposerDraft(thread.ThreadId, "Keep the original FIFO project draft.");
        var vm = new MainWindowViewModel(store) { ActiveThread = thread };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var settings = vm.Settings;
        var view = new ProjectSettingsView { DataContext = settings };
        var window = new Window { Width = 940, Height = 1000, Content = new ScrollViewer { Content = view } };
        try
        {
            window.Show();
            settings.SelectedProject = vm.Projects.Single(row => row.Id == project);
            WaitFor(() => settings.ProjectFolders.Select(row => row.Folder.Path).SequenceEqual([api]) &&
                HasMountedFolder(api), "actual native Settings renders the single detected child without FIFO delay");
            Require(!settings.HasProjectFileError && !settings.IsProjectActionEditorOpen &&
                Kind(fifo) == "fifo" && Kind(modules) == "fifo",
                "native Settings skips both special names without opening an editor or changing either FIFO");
            settings.SelectedProject = vm.Projects.Single(row => row.Id == normalProject);
            WaitFor(() => settings.ProjectFolders.Select(row => row.Folder.Path).SequenceEqual([ordinaryApi]) &&
                HasMountedFolder(ordinaryApi), "ordinary config still applies ignore policy to the real mounted folder list");
            Require(!HasMountedFolder(ordinaryIgnored) && !settings.HasProjectFileError &&
                File.ReadAllBytes(normalConfig).SequenceEqual(equalCap) &&
                Kind(fifo) == "fifo" && Kind(modules) == "fifo" && vm.ActiveThread?.ThreadId == thread.ThreadId,
                "ordinary source, excluded child, two FIFOs and active conversation stay intact");
            using var cold = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            Require(cold.ReadComposerDraft(thread.ThreadId) == "Keep the original FIFO project draft." &&
                cold.ReadProjectLocations()[project] == root && cold.ReadProjectLocations()[normalProject] == normal &&
                cold.GetThread(thread.ThreadId)!.Turns.Count == 0 && cold.GetThread(peer.ThreadId)!.Turns.Count == 0,
                "independent SQLite confirms unchanged project registrations, original draft and no provider execution");
            Console.WriteLine("native project config FIFO accepted: actual Settings discovers child, both FIFOs intact; cap/BOM, ordinary links/hardlinks, linked FIFO and explicit refusal preserved.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }

        ProjectFileResult ReadWithoutOpeningFifo(string owner, string pipe, bool oldWitness)
        {
            using var started = new ManualResetEventSlim();
            var read = Task.Run(() =>
            {
                started.Set();
                return ProjectFileResult.Read(owner);
            });
            Require(started.Wait(TimeSpan.FromSeconds(2)), "actual local project configuration read started");
            var watch = Stopwatch.StartNew();
            while (!read.IsCompleted && watch.Elapsed < TimeSpan.FromSeconds(7))
            {
                // A write-only nonblocking FIFO open succeeds only with a
                // kernel reader, while a safe O_PATH probe never counts.
                var writer = ProjectConfigFixtureOpen(pipe, 1 | 0x800 | 0x80000);
                if (writer >= 0)
                {
                    Require(ProjectConfigFixtureClose(writer) == 0, "fixture releases its own waiting FIFO reader");
                    Require(SpinWait.SpinUntil(() => read.IsCompleted, TimeSpan.FromSeconds(3)),
                        "the attempted reader settles after releasing the exact fixture FIFO");
                    try { _ = read.GetAwaiter().GetResult(); }
                    catch (Exception error) when (error is IOException or NotSupportedException) { }
                    if (oldWitness)
                        Console.WriteLine("native project config FIFO red: actual project settings reader attempted a blocking FIFO open; nonblocking fixture writer released it.");
                    throw new InvalidOperationException("t3.json must not be opened as a pipe");
                }
                Thread.Sleep(10);
            }
            Require(read.IsCompleted, "actual project configuration read completed without an unbounded wait");
            return read.GetAwaiter().GetResult();
        }

        string ReaderStatus(string method, string owner)
        {
            var call = typeof(ProjectContentSearch).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("missing exact fixed config reader status path");
            var task = (Task)call.Invoke(null, [owner, deadline.Token])!;
            task.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            var outcome = task.GetType().GetProperty("Result")!.GetValue(task)!;
            return method == "ReadProjectConfigAsync"
                ? outcome.GetType().GetField("Item1")!.GetValue(outcome)!.ToString()!
                : outcome.ToString()!;
        }

        bool HasMountedFolder(string path) => view.GetVisualDescendants().OfType<TextBlock>().Any(text =>
            text.IsEffectivelyVisible && text.Bounds.Height > 0 && text.DataContext is ProjectFolderRow row && row.Folder.Path == path && text.Text == path);

        string InitChild(string parent, string name)
        {
            var child = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(child, "git", ["init", "-qb", "main"], deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "", ["GIT_CONFIG_NOSYSTEM"] = "1",
                    ["GIT_CONFIG_GLOBAL"] = "/dev/null", ["GIT_TERMINAL_PROMPT"] = "0" }))
                .WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "actual local child repository initialization");
            return child;
        }

        string Kind(string path)
        {
            var start = new ProcessStartInfo("/usr/bin/stat") { UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["LC_ALL"] = "C";
            foreach (var arg in new[] { "-c", "%F", "--", path }) start.ArgumentList.Add(arg);
            var result = Task.Run(() => ProjectMachine.RunProcessAsync(start, null, deadline.Token))
                .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "actual fixture file kind is observable");
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }

    [DllImport("libc", EntryPoint = "link")]
    private static extern int ProjectConfigFixtureLink([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string target);

    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int ProjectConfigFixtureMkfifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int ProjectConfigFixtureOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "close")]
    private static extern int ProjectConfigFixtureClose(int fd);
}
