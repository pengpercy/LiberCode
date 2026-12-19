using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeChangesAutomaticBase()
    {
        if (!OperatingSystem.IsLinux()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "exact-changes-auto-fixture";
        const string special = "feat\u00A0";
        const string specialFull = "refs/heads/" + special;
        const string config = "branch.work.t3-merge-base-ref";
        const string ownDraft = "Leave this original draft alone.";
        const string peerDraft = "Leave this neighbor draft alone.";
        using var fixture = new TempInspectorFindDirectory();
        var repo = fixture.Root.CreateSubdirectory("repo").FullName;
        var db = Path.Combine(fixture.Root.FullName, "fixture.sqlite");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        Git("init", "-qb", "automatic");
        Git("config", "user.name", "Fixture");
        Git("config", "user.email", "fixture@example.invalid");
        Git("config", "commit.gpgsign", "false");
        Git("config", "core.hooksPath", Path.Combine(repo, ".git", "no-hooks"));
        Git("commit", "--allow-empty", "-qm", "automatic baseline");
        Git("branch", "feat");
        Git("switch", "-qc", special);
        CommitFile("earlier.txt", "earlier committed file\n");
        Git("switch", "-qc", "work");
        CommitFile("later.txt", "later committed file\n");
        Git("config", config, "refs/heads/automatic");
        File.WriteAllText(Path.Combine(repo, "local.txt"), "unsent untracked local file\n");
        var initialRefs = Git("show-ref");
        var initialHead = Git("rev-parse", "HEAD");
        var indexPath = Git("rev-parse", "--path-format=absolute", "--git-path", "index");
        var index = File.ReadAllBytes(indexPath);
        Require(Git("for-each-ref", "--format=%(refname)", "refs/heads")!.Split('\n')
            .Contains(specialFull, StringComparer.Ordinal), "real fixture Git preserves the trailing NBSP ref bytes");

        using var store = new SqliteOrchestrationEngine(db);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, repo);
        var owner = store.CreateThread(project, "Fixture", "Exact local Changes owner", Selection);
        var other = store.CreateThread(project, "Fixture", "Independent same-checkout owner", Selection);
        store.WriteComposerDraft(owner.ThreadId, ownDraft);
        store.WriteComposerDraft(other.ThreadId, peerDraft);
        var vm = new MainWindowViewModel(store) { IsTerminalOpen = false };
        if (!vm.Projects.Any(item => item.Id == project))
            vm.Projects.Add(new ProjectOption(project, "Automatic compare fixture", "Local", repo));
        vm.ActiveThread = owner;
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var view = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 790, Height = 640, Content = view };
        try
        {
            window.Show(); window.Activate();
            vm.SelectInspectorTabCommand.Execute("Diff");
            var trigger = view.FindControl<Button>("DiffCompareTargetButton")!;
            var flyout = (Flyout)trigger.Flyout!;
            var picker = (StackPanel)flyout.Content!;
            var search = picker.Children.OfType<TextBox>().Single(x => x.Name == "DiffCompareSearchBox");
            var choices = (ItemsControl)picker.Children.OfType<ScrollViewer>().Single().Content!;
            var ownerFields = typeof(MainWindowViewModel).GetField("_diffRowsRequest", hidden)!;
            WaitFor(() => window.IsActive && trigger.IsEffectivelyVisible && vm.IsDiffTab && !vm.IsDiffLoading &&
                vm.ActiveThread?.ProjectId == project && vm.Projects.Any(item => item.Id == project && !item.IsRemote && !item.IsArchived) && Paths().SequenceEqual(["earlier.txt", "later.txt", "local.txt"]),
                "actual Changes opens on the configured Automatic baseline with exact three rows");
            var automaticRef = vm.DiffCompareRef;
            Require(automaticRef is "automatic" or "refs/heads/automatic" && DraftsAndHistoryUnchanged(),
                "the starting presentation is the checked real repository default, not explicit HEAD");

            var prior = Request();
            OpenPicker();
            Require(search.IsFocused || search.Focus(), "the physically opened ref picker supports real typing");
            TopLevel.GetTopLevel(search)!.KeyTextInput("feat");
            WaitFor(() => Choice(choice => choice.FullName == specialFull) is not null &&
                Choice(choice => choice.FullName == "refs/heads/feat") is not null,
                "the actual searchable picker renders exact NBSP ref beside the decoy without NBSP");
            ClickInNativeHost(Choice(choice => choice.FullName == specialFull)!);
            RequireView(prior, special, ["later.txt", "local.txt"]);
            Require(!flyout.IsOpen, "physical exact ref selection closes the actual picker");

            SelectHead();
            vm.ActiveThread = other;
            RequireCurrent(other.ThreadId, automaticRef, ["earlier.txt", "later.txt", "local.txt"]);
            SelectHead();
            vm.ActiveThread = owner;
            RequireCurrent(owner.ThreadId, "HEAD", ["local.txt"]);
            OpenPicker();
            Console.WriteLine("Native Changes Automatic preflight: exact NBSP ref selected, explicit HEAD kept per conversation, configured original diff known.");
            var automatic = Choice(IsAutomatic);
            Require(automatic is not null,
                "W1209 red: the actual native comparison picker must expose a distinct Automatic restore action beside HEAD");
            prior = Request();
            ClickInNativeHost(automatic!);
            RequireView(prior, automaticRef, ["earlier.txt", "later.txt", "local.txt"]);

            vm.ActiveThread = other;
            RequireCurrent(other.ThreadId, "HEAD", ["local.txt"]);
            vm.ActiveThread = owner;
            RequireCurrent(owner.ThreadId, automaticRef, ["earlier.txt", "later.txt", "local.txt"]);
            Require(Git("rev-parse", "HEAD") == initialHead && Git("branch", "--show-current") == "work" &&
                Git("show-ref") == initialRefs && Git("config", "--get", config) == "refs/heads/automatic" &&
                File.ReadAllBytes(indexPath).SequenceEqual(index) &&
                !File.Exists(Path.Combine(repo, ".git", "FETCH_HEAD")) && DraftsAndHistoryUnchanged(),
                "comparison presentation changes no repository state, settings or either owner's draft/history");
            Console.WriteLine("Native Changes Automatic accepted: exact NBSP ref, explicit HEAD, restored configured rows, unrelated conversation override unchanged.");

            int Request() => (int)ownerFields.GetValue(vm)!;
            string[] Paths() => vm.InspectorDiffFiles.Select(row => row.RelativePath).Order(StringComparer.Ordinal).ToArray();
            void OpenPicker()
            {
                ClickInNativeHost(trigger);
                WaitFor(() => flyout.IsOpen && Choice(choice => choice is { FullName: null, Label: "HEAD" }) is not null,
                    "physical Changes trigger exposes the actual available HEAD row in its owned opened picker");
            }
            Button? Choice(Func<GitDiffBaseReference, bool> predicate) => choices.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.IsEffectivelyVisible && button.Bounds.Width > 0 &&
                    button.DataContext is GitDiffBaseReference choice && predicate(choice));
            static bool IsAutomatic(GitDiffBaseReference option) =>
                option.Label is "自动（仓库默认）" or "Automatic (repository default)" or "自动" or "Automatic";
            void SelectHead()
            {
                var previous = Request();
                OpenPicker();
                ClickInNativeHost(Choice(choice => choice is { FullName: null, Label: "HEAD" })!);
                RequireView(previous, "HEAD", ["local.txt"]);
            }
            void RequireView(int previous, string label, string[] expected) =>
                WaitFor(() => Request() != previous && !vm.IsDiffLoading && vm.DiffCompareRef == label &&
                    Paths().SequenceEqual(expected), "the newly published real diff uses the exact chosen comparison ref and rows");
            void RequireCurrent(string ownerId, string label, string[] expected)
            {
                if (!vm.IsDiffTab) vm.SelectInspectorTabCommand.Execute("Diff");
                WaitFor(() => vm.ActiveThread?.ThreadId == ownerId && !vm.IsDiffLoading &&
                    vm.DiffCompareRef == label && Paths().SequenceEqual(expected),
                    "the exact next conversation uses its own explicit or configured comparison");
            }
            bool DraftsAndHistoryUnchanged() => reader.ReadComposerDraft(owner.ThreadId) == ownDraft &&
                reader.ReadComposerDraft(other.ThreadId) == peerDraft && reader.ReadComposerQueue().Count == 0 &&
                reader.GetThread(owner.ThreadId)?.Turns.Count == 0 && reader.GetThread(other.ThreadId)?.Turns.Count == 0;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
        return;

        void CommitFile(string relative, string text)
        {
            File.WriteAllText(Path.Combine(repo, relative), text);
            Git("add", "--", relative);
            Git("commit", "-qm", "add " + relative);
        }
        string Git(params string[] args)
        {
            var result = Task.Run(() => ProjectMachine.Local.RunAsync(repo, "/usr/bin/git", args, deadline.Token,
                environment: new Dictionary<string, string> { ["GIT_ALLOW_PROTOCOL"] = "file",
                    ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_CONFIG_GLOBAL"] = "/dev/null" })).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "fixture-local Git command succeeded: " + string.Join(' ', args));
            return result.StdOut.TrimEnd('\r', '\n');
        }
        static void ClickInNativeHost(Button button)
        {
            button.BringIntoView();
            Pump(90);
            var host = TopLevel.GetTopLevel(button)!;
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), host)!.Value;
            Require(host.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                "the actual native comparison picker action owns hit-tested pointer input");
            host.MouseMove(point);
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            Pump(130);
        }
    }
}
