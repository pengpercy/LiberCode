using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen WorkspaceEntries.test.ts:588: directory mode admits dot siblings,
    // an explicit hidden prefix only admits matching dot directories. The
    // adversarial ordinary/fuzzy siblings exercise the native missing barrier.
    internal static void NativeProjectFolderHiddenPrefix()
    {
        Require(OperatingSystem.IsLinux(), "private Linux local picker fixture");
        var fixture = Directory.CreateTempSubdirectory("lc-hidden-folder-prefix-");
        var oldHome = Environment.GetEnvironmentVariable("HOME");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Environment.SetEnvironmentVariable("HOME", fixture.FullName);
            Require(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) == fixture.FullName,
                "the project picker uses only the disposable home");
            var frozen = fixture.CreateSubdirectory("frozen");
            var adversarial = fixture.CreateSubdirectory("adversarial");
            foreach (var folder in new[] { frozen, adversarial })
            foreach (var name in new[] { ".config", "config" })
                File.WriteAllText(Path.Combine(folder.CreateSubdirectory(name).FullName, "settings.json"), "{}");
            foreach (var name in new[] { ".app.config", "my.config", "other.c" })
                adversarial.CreateSubdirectory(name);
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("folder-hidden-fixture", "Fixture", "Hidden folder prefix", Selection);
            var vm = workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
            var before = vm.Projects.ToArray();
            var flyout = new WorkspaceFlyout { DataContext = vm };
            var host = window = new Window { Content = flyout, Width = 860, Height = 720 };
            host.Show(); host.Activate();
            vm.OpenAddProjectCommand.Execute(null);
            var source = flyout.FindControl<TextBox>("ProjectSourceField")!;
            var field = flyout.FindControl<TextBox>("ProjectPathField")!;
            var list = flyout.FindControl<ListBox>("ProjectFolderList")!;
            WaitFor(() => source.IsEffectivelyVisible && source.IsFocused,
                "real Add Project source picker is mounted and focused");
            host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            WaitFor(() => field.IsEffectivelyVisible && field.IsFocused,
                "actual local folder path editor is mounted and focused");

            Type(frozen.FullName + Path.DirectorySeparatorChar);
            Require(Names().SequenceEqual([".config", "config"]) && UpOwned(frozen),
                "frozen directory mode displays both dot and ordinary siblings plus the existing parent row");
            Type(Path.Combine(frozen.FullName, ".c"));
            Require(Names().SequenceEqual([".config"]) && NoUp() && ExactPaths(frozen),
                "exact frozen hidden prefix returns only the literal dot directory");
            Require(Durable(), "frozen pair and directory mode never register a project or send");
            Console.WriteLine("native project hidden prefix preflight: actual private folder picker, frozen dot and ordinary siblings, exact .c row, existing Up row and no registration.");

            Type(adversarial.FullName + Path.DirectorySeparatorChar);
            Require(Names().SequenceEqual([".app.config", ".config", "config", "my.config", "other.c"]) &&
                UpOwned(adversarial) && ExactPaths(adversarial),
                "actual directory mode still displays all ordinary and hidden siblings");
            Type(Path.Combine(adversarial.FullName, ".c"));
            if (Names().Contains("my.config") && Names().Contains("other.c"))
                Console.WriteLine("native project hidden prefix old outcome: actual .c input erroneously includes ordinary fuzzy sibling names.");
            Require(Names().SequenceEqual([".config"]) && NoUp() && ExactPaths(adversarial) &&
                Rows().Single().Name.StartsWith(".c", StringComparison.OrdinalIgnoreCase),
                "native project hidden prefix red: explicit dot prefix must not admit ordinary or non-prefix fuzzy folders");
            Type(Path.Combine(adversarial.FullName, ".C"));
            Require(Names().SequenceEqual([".config"]) && NoUp() && ExactPaths(adversarial),
                "existing ordinal case-insensitive matching is preserved for literal hidden prefixes");
            Type(Path.Combine(adversarial.FullName, ".app.c"));
            Require(Names().SequenceEqual([".app.config"]) && NoUp() && ExactPaths(adversarial),
                "a different literal dot prefix selects its own exact hidden sibling");
            Type(Path.Combine(adversarial.FullName, "c"));
            Require(Names().Order(StringComparer.Ordinal).SequenceEqual(["config", "my.config", "other.c"]) &&
                NoUp() && ExactPaths(adversarial) && Rows().Any(row => !row.Name.StartsWith("c", StringComparison.OrdinalIgnoreCase)),
                "ordinary input retains fuzzy ordinary siblings and continues hiding dot names");
            Type(adversarial.FullName + Path.DirectorySeparatorChar);
            Require(Names().SequenceEqual([".app.config", ".config", "config", "my.config", "other.c"]) &&
                UpOwned(adversarial) && Durable(),
                "clearing the explicit prefix to directory mode restores all exact siblings and the parent row");
            Console.WriteLine("native project hidden prefix accepted: physical exact dot prefix, ordinary fuzzy rows and directory Up retained; no project registration.");

            ProjectFolderChoice[] Rows() => (list.ItemsSource as ProjectFolderChoice[] ?? [])
                .Where(row => row.Icon == "FolderIcon").ToArray();
            string[] Names() => Rows().Select(row => row.Name).ToArray();
            bool NoUp() => list.ItemsSource is ProjectFolderChoice[] rows && rows.All(row => row.Icon == "FolderIcon");
            bool UpOwned(DirectoryInfo directory) => list.ItemsSource is ProjectFolderChoice[] rows && rows.Length > 1 &&
                rows[0].Icon == "UpIcon" && rows[0].Path == directory.Parent!.FullName &&
                rows.Skip(1).All(row => row.Icon == "FolderIcon") && ExactPaths(directory);
            bool ExactPaths(DirectoryInfo directory) => Rows().All(row =>
                row.Path == Path.Combine(directory.FullName, row.Name));
            bool Durable() => vm.IsAddProjectOpen && vm.Projects.SequenceEqual(before) &&
                vm.ActiveThread?.ThreadId == thread.ThreadId &&
                engine.GetThread(thread.ThreadId)!.Turns.Count == 0;
            void Type(string text)
            {
                Require(field.IsFocused || field.Focus(), "actual native path field owns keyboard input");
                field.SelectAll();
                host.KeyTextInput(text);
                WaitFor(() => field.Text == text && field.IsFocused && list.SelectedItem is null &&
                    list.ItemsSource is ProjectFolderChoice[] rows && rows.Length > 0 &&
                    rows.Select((row, i) => list.ContainerFromIndex(i) is ListBoxItem
                    {
                        IsEffectivelyVisible: true, Bounds: { Width: > 0, Height: > 0 },
                        DataContext: ProjectFolderChoice mounted
                    } && ReferenceEquals(mounted, row)).All(value => value),
                    "physical hidden-folder query publishes complete exact mounted sibling identities in order");
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(workspace, null);
            Environment.SetEnvironmentVariable("HOME", oldHome);
            fixture.Delete(recursive: true);
        }
    }
}
