using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeCloneShorthand(bool padded, bool localDestinationNames = false)
    {
        // T3 projects.test.ts:17–24. Never supply a destination: even on the old
        // implementation, source validation cannot proceed to the filesystem or Git.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var temp = Directory.CreateTempSubdirectory("libercode-clone-input-");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            var vm = workspace = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var palette = new WorkspaceFlyout { DataContext = vm };
            window = new Window { Width = 720, Height = 640, Content = palette };
            window.Show();
            vm.OpenAddProjectCommand.Execute(null);
            Press(palette.FindControl<Button>("CloneRepositorySource")!);
            var checkWorkspace = CaptureScratchBaseline(vm, store, temp);
            var source = palette.FindControl<TextBox>("CloneRepositoryInput")!;
            var destination = palette.FindControl<TextBox>("CloneDestinationInput")!;
            var submit = palette.FindControl<Button>("SubmitCloneRepository")!;
            var cancel = palette.FindControl<Button>("CancelCloneRepository")!;
            var hint = palette.FindControl<TextBlock>("CloneRepositoryProgress")!;
            var error = palette.FindControl<TextBlock>("CloneRepositoryError")!;
            var attempts = 0;
            cancel.PropertyChanged += (_, change) =>
            {
                if (change.Property == Control.IsVisibleProperty && cancel.IsVisible) attempts++;
            };

            if (localDestinationNames)
            {
                CheckLocalDestinationNames();
                return;
            }

            var input = padded ? "  pingdotgg/t3code  " : "imputnet/helium";
            var expected = padded ? "https://github.com/pingdotgg/t3code.git" : "https://github.com/imputnet/helium.git";
            source.Text = input;
            Require(source.Text == input && source.IsEffectivelyVisible, "unsubmitted shorthand stays editable");
            Submit();
            Require(source.Text == expected, "first click must expand the GitHub shorthand to its exact HTTPS URL for review");
            Require(attempts == 0 && !cancel.IsVisible && !error.IsVisible && hint.IsEffectivelyVisible &&
                (hint.Text is "请核对 GitHub 地址，再点击克隆。" or "Check the GitHub URL, then click Clone.") &&
                source.IsEnabled && destination.IsEnabled && submit.IsEnabled && vm.IsAddProjectOpen,
                "review is visible before any attempt and keeps both fields editable");

            Submit();
            RequireRejected(expected, 1);
            source.Text = "acme/Project.git";
            Submit();
            Require(source.Text == "https://github.com/acme/Project.git" && !error.IsVisible && attempts == 1,
                "another shorthand clears the old validation error and never appends a second suffix");
            source.Text = "https://gitlab.com/group/project.git";
            Require(string.IsNullOrEmpty(hint.Text), "editing the expanded URL clears the GitHub review hint");
            Submit();
            RequireRejected("https://gitlab.com/group/project.git", 2);
            source.Text = temp.FullName;
            Submit();
            RequireRejected(temp.FullName, 3);
            source.Text = "group/subgroup/project";
            Submit();
            RequireRejected("group/subgroup/project", 4);
            if (!padded)
            {
                CheckCloneDestinationPicker();
                CheckBrowserCloneReview();
            }

            void CheckLocalDestinationNames()
            {
                // Frozen projects.test.ts:64–91, literal local path names only.
                // The picker only edits the draft. Never press Submit in this selector.
                var browse = palette.FindControl<Button>("BrowseCloneDestination")!;
                var folder = Directory.CreateTempSubdirectory("libercode-clone-local-name-picker-");
                try
                {
                    var sources = folder.CreateSubdirectory("sources");
                    var parent = folder.CreateSubdirectory("checkout").FullName;
                    var number = sources.CreateSubdirectory("firmware#2.git").FullName;
                    var spaced = sources.CreateSubdirectory("Project With Space.git").FullName;
                    var named = folder.CreateSubdirectory("firmware#2").FullName;
                    var selection = typeof(WorkspaceFlyout).GetProperty("CloneDestinationChooser", hidden)!;
                    var picked = parent;
                    var calls = 0;
                    selection.SetValue(palette, (Func<FolderPickerOpenOptions, Task<IReadOnlyList<IStorageFolder>>>)(async options =>
                    {
                        Require(!options.AllowMultiple && !string.IsNullOrWhiteSpace(options.Title),
                            "the actual folder picker owns a single local selection");
                        calls++;
                        var item = await window!.StorageProvider.TryGetFolderFromPathAsync(new Uri(picked));
                        Require(item is not null, "the storage adapter supplies a real local directory");
                        return [item!];
                    }));

                    Pick(number, parent, 1);
                    Console.WriteLine("native clone local name preflight: real folder picker returned local parent for literal firmware#2.git; no clone");
                    if (destination.Text == "" && error.IsEffectivelyVisible &&
                        (error.Text is "请输入仓库地址并选择本地目标文件夹。" or "Enter a repository address and choose a local destination folder."))
                        Console.WriteLine("native clone local name old outcome: actual picker refused the literal local basename");
                    Require(destination.Text == Path.Combine(parent, "firmware#2") && !error.IsEffectivelyVisible,
                        "native clone local name red: physical Browse must suggest the literal firmware#2 leaf");
                    Pick(spaced, parent, 2);
                    Require(destination.Text == Path.Combine(parent, "Project With Space") && !error.IsEffectivelyVisible,
                        "physical Browse suggests the exact local leaf with interior spaces");
                    Pick(number, named, 3);
                    Require(destination.Text == named + Path.DirectorySeparatorChar && error.IsEffectivelyVisible &&
                        (error.Text is "请选择尚不存在的本地目标文件夹。" or "Choose a local destination folder that does not yet exist."),
                        "already named local directory never nests again and keeps existing no-overwrite warning");
                    checkWorkspace();
                    Require(Directory.EnumerateFileSystemEntries(sources.FullName).Order().SequenceEqual(new[] { number, spaced }.Order()) &&
                        !Directory.EnumerateFileSystemEntries(parent).Any() && !Directory.EnumerateFileSystemEntries(named).Any() &&
                        !Directory.EnumerateFileSystemEntries(number).Any() && !Directory.EnumerateFileSystemEntries(spaced).Any(),
                        "picker never opens the source repositories or creates any destination/staging path");
                    Console.WriteLine("Native clone local destination names: exact literal hash and space leaves, existing-directory warning, no clone.");

                    void Pick(string localSource, string target, int expectedCalls)
                    {
                        picked = target;
                        source.Text = localSource;
                        destination.Text = "";
                        Press(browse);
                        WaitFor(() => calls == expectedCalls && browse.IsEnabled && submit.IsEnabled,
                            "physical Browse returns the real local folder and retires the picker");
                        Require(source.Text == localSource && destination.IsEnabled && !cancel.IsEffectivelyVisible && attempts == 0 &&
                            vm.IsAddProjectOpen && !Directory.EnumerateFileSystemEntries(parent).Any(),
                            "the actual picker preserves the editable source and cannot launch a clone");
                        checkWorkspace();
                    }
                }
                finally { folder.Delete(recursive: true); }
            }

            void CheckBrowserCloneReview()
            {
                destination.Text = "";
                var before = attempts;
                // Keep the destination missing even on the old version. Clicking
                // can hit source validation but cannot start Git or create a checkout.
                source.Text = "https://github.com/pingdotgg/t3code/tree/main";
                Press(submit);
                Require(source.Text == "https://github.com/pingdotgg/t3code.git",
                    "native clone browser route old red: the known GitHub page must become a repository address for review");
                Require(attempts == before && !cancel.IsVisible && !error.IsVisible && destination.Text == "" &&
                    (hint.Text is "请核对仓库地址，再点击克隆。" or "Check the repository URL, then click Clone."),
                    "reviewing the derived remote URL cannot start any clone or use the previous selected directory");
                source.Text = "https://gitlab.com/gitlab-org/gitlab-runner/-/tree/main";
                Require(string.IsNullOrEmpty(hint.Text), "editing a suggested browser URL clears its review notice");
                Press(submit);
                Require(source.Text == "https://gitlab.com/gitlab-org/gitlab-runner.git" && attempts == before && !cancel.IsVisible,
                    "the known GitLab page has its own repository route and remains in review");
                source.Text = "https://github.com/pingdotgg/t3code/tree/release.git";
                Press(submit);
                Require(source.Text == "https://github.com/pingdotgg/t3code.git" && attempts == before,
                    "a branch named release.git is never mistaken for the repository");
                source.Text = "https://gitlab.com/fixture/other/subgroup/repo/-/blob/main/docs/file.txt";
                Press(submit);
                Require(source.Text == "https://gitlab.com/fixture/other/subgroup/repo.git" && attempts == before,
                    "a GitLab file page retains the nested group path and removes only the browser route");
                var suggest = typeof(GitProjectClone).GetMethod("SuggestRepositoryUrlFromBrowser")!;
                foreach (var value in new[]
                {
                    "https://alice:example@github.com/team/repo/tree/main",
                    "https://github.example.test/team/repo/tree/main",
                    "https://gitlab.com/acme/tools/src/branch/worker.git",
                    "https://github.com/owner/repo.git",
                    "http://github.com/team/repo/tree/main",
                    "https://github.com/owner%2Frepo/project/tree/main",
                    "https://github.com/team/old/../repo/tree/main",
                    "https://github.com/team/old/%2e%2e/repo/tree/main",
                    @"https://github.com/team\repo/tree/main"
                })
                    Require(suggest.Invoke(null, [value]) is null,
                        "a candidate outside known credential-free browser routes is not silently rewritten");
                checkWorkspace();
                Console.WriteLine("Native clone browser review: GitHub and GitLab page routes narrowed to editable repository addresses, no clone.");
            }

            void CheckCloneDestinationPicker()
            {
                var browse = palette.FindControl<Button>("BrowseCloneDestination");
                Require(browse is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "native clone Browse destination old red: the real clone form needs a folder chooser without submitting");
                var folder = Directory.CreateTempSubdirectory("libercode-clone-picker-fixture-");
                try
                {
                    var parent = folder.CreateSubdirectory("code").FullName;
                    var named = folder.CreateSubdirectory("repo").FullName;
                    var otherCase = Path.Combine(folder.FullName, "Repo");
                    var selection = typeof(WorkspaceFlyout).GetProperty("CloneDestinationChooser", hidden)!;
                    var count = 0;
                    var sourceUrl = "https://github.com/fixture/repo.git";
                    source.Text = sourceUrl;
                    destination.Text = "";
                    selection.SetValue(palette, (Func<FolderPickerOpenOptions, Task<IReadOnlyList<IStorageFolder>>>)(async options =>
                    {
                        Require(!options.AllowMultiple && !string.IsNullOrWhiteSpace(options.Title),
                            "clone uses the real single-folder picker contract");
                        var path = ++count == 1 ? parent : named;
                        var item = await window!.StorageProvider.TryGetFolderFromPathAsync(new Uri(path));
                        Require(item is not null, "the storage adapter supplies an actual local temporary folder");
                        return [item!];
                    }));
                    Press(browse!);
                    WaitFor(() => destination.Text == Path.Combine(parent, "repo"),
                        "physical Browse suggests the safe repo leaf in the selected parent without creating it");
                    Require(!Directory.Exists(destination.Text) && !error.IsVisible && source.Text == sourceUrl,
                        "the normal chosen target stays an editable draft, with source unchanged");
                    Press(browse!);
                    WaitFor(() => destination.Text == named + Path.DirectorySeparatorChar,
                        "the selected folder already named repo is not nested again");
                    Require(error.IsVisible && (error.Text is "请选择尚不存在的本地目标文件夹。" or
                        "Choose a local destination folder that does not yet exist."),
                        "the existing-folder suggestion does not imply it is safe to clone into it");
                    var suggest = typeof(GitProjectClone).GetMethod("SuggestPickedDestination")!;
                    string? Suggest(string url, string? path) => (string?)suggest.Invoke(null, [url, path]);
                    Require(Suggest(sourceUrl, parent + Path.DirectorySeparatorChar) == Path.Combine(parent, "repo") &&
                        Suggest(sourceUrl, Path.GetPathRoot(parent)) == Path.Combine(Path.GetPathRoot(parent)!, "repo") &&
                        Suggest(sourceUrl, otherCase) == (OperatingSystem.IsWindows() ?
                            otherCase + Path.DirectorySeparatorChar : Path.Combine(otherCase, "repo")) &&
                        Suggest("https://host/x/%2Fetc.git", parent) is null &&
                        Suggest("https://user:pass@host/repo.git", parent) is null,
                        "the lexical suggestion handles trailing separators and filesystem root, rejects embedded separators and credentials");

                    var pending = new TaskCompletionSource<IReadOnlyList<IStorageFolder>>(TaskCreationOptions.RunContinuationsAsynchronously);
                    selection.SetValue(palette, (Func<FolderPickerOpenOptions, Task<IReadOnlyList<IStorageFolder>>>)(_ => pending.Task));
                    Press(browse!);
                    Require(!browse!.IsEnabled, "one owned folder picker is in flight");
                    source.Text = "https://github.com/fixture/other.git";
                    source.Text = sourceUrl;
                    var returned = window!.StorageProvider.TryGetFolderFromPathAsync(new Uri(parent)).GetAwaiter().GetResult();
                    Require(returned is not null, "the late response is a real local directory");
                    pending.SetResult([returned!]);
                    WaitFor(() => browse.IsEnabled, "stale chooser completion retires");
                    Require(destination.Text == named + Path.DirectorySeparatorChar && source.Text == sourceUrl,
                        "a source edit and restore still reject late picker output");
                    var previousForm = new TaskCompletionSource<IReadOnlyList<IStorageFolder>>(TaskCreationOptions.RunContinuationsAsynchronously);
                    selection.SetValue(palette, (Func<FolderPickerOpenOptions, Task<IReadOnlyList<IStorageFolder>>>)(_ => previousForm.Task));
                    Press(browse);
                    Press(palette.FindControl<Button>("ProjectBackButton")!);
                    Press(palette.FindControl<Button>("CloneRepositorySource")!);
                    source.Text = sourceUrl;
                    destination.Text = named + Path.DirectorySeparatorChar;
                    returned = window.StorageProvider.TryGetFolderFromPathAsync(new Uri(parent)).GetAwaiter().GetResult();
                    Require(returned is not null, "the previous form returns a real local folder");
                    previousForm.SetResult([returned!]);
                    WaitFor(() => browse.IsEnabled, "the old form's picker retires after physical re-entry");
                    Require(destination.Text == named + Path.DirectorySeparatorChar && source.Text == sourceUrl,
                        "reopening a clone form with the same input strings still refuses old picker output");
                    selection.SetValue(palette, (Func<FolderPickerOpenOptions, Task<IReadOnlyList<IStorageFolder>>>)
                        (_ => Task.FromResult<IReadOnlyList<IStorageFolder>>([])));
                    Press(browse);
                    Require(destination.Text == named + Path.DirectorySeparatorChar && attempts == 4 &&
                        !cancel.IsVisible && submit.IsEnabled && !Directory.EnumerateFileSystemEntries(parent).Any() &&
                        !Directory.EnumerateFileSystemEntries(named).Any(),
                        "cancel and Browse never launch or stage a clone, even for existing destinations");
                    checkWorkspace();
                    Console.WriteLine("Native clone Browse resolved the exact local draft, rejected late picker and left storage unchanged.");
                }
                finally { folder.Delete(recursive: true); }
            }

            static Action CaptureScratchBaseline(MainWindowViewModel vm, SqliteOrchestrationEngine store, DirectoryInfo temp)
            {
                // A fresh desktop registers its own scratch project before the clone form opens.
                const string id = "libercode-local-scratch";
                const string tokenKey = "desktop.scratch-directory-id";
                WaitFor(() => vm.IsScratchDraft && vm.Projects.Count == 1 && vm.Projects[0].Id == id,
                    "the fresh desktop has opened its reserved scratch draft");
                var token = store.ReadSetting(tokenKey);
                Require(Guid.TryParseExact(token, "N", out var guid), "scratch ownership token is present");
                var root = Path.Combine(temp.FullName, $"scratch-{guid:N}");
                var locations = store.ReadProjectLocations().ToArray();
                var projects = vm.Projects.ToArray();
                var scratch = projects.Single();
                var name = scratch.Name;
                var directories = Directory.GetDirectories(temp.FullName);
                Require(locations.Length == 1 && locations[0].Key == id && locations[0].Value == root &&
                    vm.DraftProject == scratch && scratch.Location == root && scratch.Device == "local" &&
                    !scratch.IsArchived && !scratch.IsRemote && directories.Length == 1 && directories[0] == root &&
                    EmptyScratch(), "only the owned empty scratch directory is present before submitting");

                return () =>
                {
                    Require(store.ReadSetting(tokenKey) == token && store.ReadProjectLocations().SequenceEqual(locations),
                        "an empty target never adds, removes or rewrites any project registration");
                    Require(vm.Projects.SequenceEqual(projects) && vm.IsScratchDraft && vm.DraftProject == scratch &&
                        scratch.Id == id && scratch.Name == name && scratch.Location == root && scratch.Device == "local" &&
                        !scratch.IsArchived && !scratch.IsRemote, "the original scratch project still owns the draft");
                    Require(Directory.GetDirectories(temp.FullName).SequenceEqual(directories) && EmptyScratch(),
                        "an empty target never creates a checkout or staging directory");
                };

                bool EmptyScratch() => !File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint) &&
                    !Directory.EnumerateFileSystemEntries(root).Any();
            }

            void Submit()
            {
                Require(string.IsNullOrEmpty(destination.Text), "every click is fenced by an empty clone target");
                Press(submit);
                checkWorkspace();
            }
            void RequireRejected(string unchanged, int count) =>
                Require(attempts == count && error.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(error.Text) &&
                    source.Text == unchanged && string.IsNullOrEmpty(destination.Text) && string.IsNullOrEmpty(hint.Text) &&
                    !cancel.IsVisible && submit.IsEnabled && vm.IsAddProjectOpen,
                    "explicit input reaches only the existing empty-destination validation");
            void Press(Button button)
            {
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                    window!.InputHitTest(Center(button, window!)) is Avalonia.Visual hit &&
                    (hit == button || button.IsVisualAncestorOf(hit)), "the actual Add Project button receives the pointer");
                var clicks = 0;
                button.Click += Count;
                try { Click(window!, button); }
                finally { button.Click -= Count; }
                Require(clicks == 1, "one physical click reaches the intended form action");
                void Count(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => clicks++;
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            store?.Dispose();
            temp.Delete(recursive: true);
        }
    }
}
