using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCreateManagedProjectFolder() => NativeCreateManagedProjectFolder(closeBeforeClick: false);
    internal static void NativeManagedProjectFolderAfterShutdown() => NativeCreateManagedProjectFolder(closeBeforeClick: true);

    private static void NativeCreateManagedProjectFolder(bool closeBeforeClick)
    {
        Require(OperatingSystem.IsLinux() &&
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64,
            "this fixture exercises the Linux x64 private-root creator only");
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        // Refuse before any write except under the fresh dedicated runner home.
        // Neither the normal account nor a general temp profile is acceptable.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        const string prefix = "libercode-w1081.";
        var leaf = Path.GetFileName(home);
        Require(Path.GetDirectoryName(home) == "/tmp" &&
            leaf.StartsWith(prefix, StringComparison.Ordinal) && leaf.Length == prefix.Length + 8 &&
            leaf[prefix.Length..].All(char.IsAsciiLetterOrDigit) &&
            home == Path.GetFullPath(home) && Directory.Exists(home) &&
            new DirectoryInfo(home).LinkTarget is null && File.GetUnixFileMode(home) == privateDirectory &&
            Path.TrimEndingDirectorySeparator(Path.GetTempPath()) == Path.Combine(home, "tmp"),
            "W1081 runner must provide a freshly named isolated synthetic UserProfile and its private temp path");
        var privateRoot = Path.Combine(home, ".libercode");
        Require(!Path.Exists(privateRoot) && new DirectoryInfo(privateRoot).LinkTarget is null,
            "the isolated profile has no existing app data to read, change or clean");
        var fixture = Directory.CreateDirectory(privateRoot, privateDirectory);
        var database = Path.Combine(privateRoot, "libercode.db");
        var root = Path.Combine(privateRoot, "managed-projects");
        var expected = Path.Combine(root, "cafe-creme");
        try
        {
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var model = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(model.Settings, null);
            var flyout = new WorkspaceFlyout { DataContext = model };
            var window = new Window { Width = 860, Height = 690, Content = flyout };
            window.Show();
            window.Activate();
            try
            {
                var initialProjects = model.Projects.Select(project => project.Id).ToArray();
                var initialLocations = store.ReadProjectLocations().OrderBy(row => row.Key, StringComparer.Ordinal).ToArray();
                model.OpenAddProjectCommand.Execute(null);
                WaitFor(() => model.IsAddProjectOpen &&
                    flyout.FindControl<Button>("LocalFolderSource") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "the real Add Project overlay exposes its existing local folder source");
                Require(!Path.Exists(root) && !Path.Exists(expected), "opening existing Add Project does not write a directory");
                Console.WriteLine("W1081 native preflight: real Add Project sources mounted without creating the managed folder.");
                var newFolder = flyout.FindControl<Button>("NewManagedLocalFolderSource");
                Require(newFolder is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "W1081 red: Add Project exposes the managed local folder creation action on Linux.");
                var source = newFolder!;
                WaitFor(() => window.IsActive && source.Bounds.Width > 0 && source.Bounds.Height > 0 &&
                    window.InputHitTest(Center(source, window)) is Avalonia.Visual hit &&
                    (hit == source || source.IsVisualAncestorOf(hit)),
                    "the realized managed folder source receives the actual pointer");
                var clicks = 0;
                source.Click += CountClick;
                try { Click(window, source); }
                finally { source.Click -= CountClick; }
                Require(clicks == 1, "the mounted managed folder source receives exactly one actual click");
                void CountClick(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => clicks++;
                var name = flyout.FindControl<TextBox>("ManagedFolderNameInput")!;
                var preview = flyout.FindControl<TextBlock>("ManagedFolderPreview")!;
                var create = flyout.FindControl<Button>("CreateManagedFolderButton")!;
                WaitFor(() => name.IsEffectivelyVisible && name.IsFocused, "the real managed folder name editor accepts focus");

                const string frozen = "  Café & Crème!  ";
                window.KeyTextInput(frozen);
                WaitFor(() => name.Text == frozen && preview.IsEffectivelyVisible &&
                    preview.Text?.EndsWith(Path.Combine("managed-projects", "cafe-creme"), StringComparison.Ordinal) == true &&
                    create.IsEffectivelyVisible && create.IsEffectivelyEnabled,
                    "native text input previews the exact portable name in the managed location");
                Require(!Path.Exists(root) && !Path.Exists(expected) &&
                    store.ReadProjectLocations().OrderBy(row => row.Key, StringComparer.Ordinal).SequenceEqual(initialLocations),
                    "typing and previewing perform no filesystem creation or project registration");

                WaitFor(() => window.IsActive && preview.IsMeasureValid && preview.IsArrangeValid &&
                    create.IsEffectivelyVisible && create.IsEffectivelyEnabled &&
                    create.IsMeasureValid && create.IsArrangeValid && create.Bounds.Width > 0 && create.Bounds.Height > 0 &&
                    window.InputHitTest(Center(create, window)) is Avalonia.Visual hit &&
                    (hit == create || create.IsVisualAncestorOf(hit)),
                    "the realized create button receives the actual pointer after the preview lays out");
                if (closeBeforeClick)
                {
                    var previousPath = flyout.FindControl<TextBox>("ProjectPathField")!.Text;
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(model, null);
                    Require(model.IsAddProjectOpen && window.IsVisible && name.IsEffectivelyVisible && name.Text == frozen &&
                        !Path.Exists(root), "the same real desktop form and unchanged name remain mounted after shutdown");
                    Console.WriteLine("W1114 native preflight: closed orchestration with the same isolated managed folder form mounted.");
                    var click = 0;
                    void CountShutdownClick(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => click++;
                    create.Click += CountShutdownClick;
                    var enabled = create.IsEffectivelyEnabled;
                    try { Click(window, create); }
                    finally { create.Click -= CountShutdownClick; }
                    Require(enabled ? click == 1 : click == 0,
                        "the physical click is delivered to the same enabled control or suppressed when it is disabled");
                    Console.WriteLine("W1114 native click: actual pointer exercised the unchanged isolated form after shutdown.");
                    var authorization = typeof(MainWindowViewModel).GetProperty("ManagedLocalProjectDatabasePath", hidden)
                        ?.GetValue(model);
                    if (authorization is not null)
                    {
                        WaitFor(() => Directory.Exists(expected) &&
                            flyout.FindControl<TextBox>("ProjectPathField")!.Text == expected + Path.DirectorySeparatorChar,
                            "the stale admitted old click materially creates and fills the exact isolated managed path");
                        Console.WriteLine("W1114 native old outcome: stale post-shutdown click created and prefilled the exact folder.");
                    }
                    var pendingCreation = typeof(WorkspaceFlyout).GetField("_managedFolderCreation", hidden)
                        ?? throw new InvalidOperationException("The real managed folder operation field is required.");
                    WaitFor(() => pendingCreation.GetValue(flyout) is null,
                        "no queued managed folder operation remains after the physical click");
                    Require(!Path.Exists(root) && !Path.Exists(expected) &&
                        flyout.FindControl<TextBox>("ProjectPathField")!.Text == previousPath,
                        "W1114 red: a closed workspace must refuse managed directory creation and preserve its Add form.");
                    using var untouched = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                    Require(untouched.ReadProjectLocations().OrderBy(row => row.Key, StringComparer.Ordinal).SequenceEqual(initialLocations) &&
                        untouched.ListThreads().Count == 0 && untouched.ReadComposerQueue().Count == 0,
                        "shutdown refusal wrote no project registration or thread activity");
                    Console.WriteLine("W1114 managed folder: physical click after shutdown performed no creation, prefill or registration.");
                    return;
                }
                var createClicks = 0;
                create.Click += CountCreate;
                try { Click(window, create); }
                finally { create.Click -= CountCreate; }
                Require(createClicks == 1, "the mounted create action receives exactly one actual click");
                void CountCreate(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => createClicks++;
                var path = flyout.FindControl<TextBox>("ProjectPathField")!;
                WaitFor(() => Directory.Exists(expected) && path.IsEffectivelyVisible &&
                    path.Text == expected + Path.DirectorySeparatorChar,
                    "the explicit native create action makes the exact directory and fills the existing local Add path");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                Require(File.GetUnixFileMode(expected) == privateDirectory &&
                    !File.GetAttributes(expected).HasFlag(FileAttributes.ReparsePoint) &&
                    model.IsAddProjectOpen && model.Projects.Select(project => project.Id).SequenceEqual(initialProjects) &&
                    reopened.ReadProjectLocations().OrderBy(row => row.Key, StringComparer.Ordinal).SequenceEqual(initialLocations) &&
                    reopened.ListThreads().Count == 0 && reopened.ReadComposerQueue().Count == 0,
                    "only one private local folder was created; a fresh SQLite owner sees no project add, turn or queue");
                Require(Directory.EnumerateFileSystemEntries(root).SequenceEqual([expected]),
                    "the explicit action creates exactly one child at the previewed basename");
                Console.WriteLine("W1081 managed folder: explicit native creation made a private cafe-creme and prefilled Add without registering.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(model, null);
            }
        }
        finally
        {
            fixture.Refresh();
            if (fixture.Exists && fixture.LinkTarget is null && fixture.FullName == privateRoot &&
                File.GetUnixFileMode(privateRoot) == privateDirectory)
                fixture.Delete(recursive: true);
        }
    }
}
