using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffCapturedCounts(bool indexOnly = false)
    {
        // Frozen apps/mobile/src/features/review/reviewModel.test.ts:292.
        // Native only: prove the exact complete counts from a real local
        // tracked capture with a clipped preview, not remote metadata merging.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "diff-captured-counts", draft = "Independent unsent review draft";
        const string noticeName = "CapturedPatchCountsNotice";
        var fixture = Directory.CreateTempSubdirectory("lc-diff-captured-counts-");
        var root = fixture.CreateSubdirectory("project").FullName;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", Path.Combine(root, ".git", "no-hooks"));
            var large = Path.Combine(root, "large.txt");
            var unseen = Path.Combine(root, "unseen.txt");
            var extra = Path.Combine(root, "untracked.txt");
            var binary = Path.Combine(root, "binary.bin");
            byte[] oldBinary = [0, 1, 2], newBinary = [0, 9, 8];
            var oldLarge = Lines("old large", 3000);
            var oldUnseen = Lines("old unseen", 20);
            var newLarge = Lines("new large", 4000);
            var newUnseen = Lines("new unseen", 100);
            File.WriteAllText(large, oldLarge);
            File.WriteAllText(unseen, oldUnseen);
            File.WriteAllBytes(binary, oldBinary);
            Git("add", "--", "large.txt", "unseen.txt", "binary.bin");
            Git("commit", "-qm", "baseline");
            var head = Git("rev-parse", "HEAD").TrimEnd('\r', '\n');
            var indexPath = Path.Combine(root, ".git", "index");
            var index = File.ReadAllBytes(indexPath);
            var staged = Git("ls-files", "--stage", "-z");
            var flags = Git("ls-files", "-v", "-z");
            File.WriteAllText(large, newLarge);
            File.WriteAllText(unseen, newUnseen);
            var raw = Git("diff", "--no-ext-diff", "HEAD");
            var numstat = Git("diff", "--numstat", "--no-ext-diff", "HEAD");
            Require(numstat == "4000\t3000\tlarge.txt\n100\t20\tunseen.txt\n",
                "independent real Git numstat gives the complete frozen counts");

            var db = Path.Combine(fixture.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Fixture", "Captured counts", Selection);
            var peer = store.CreateThread(project, "Fixture", "Peer", Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            store.WriteComposerDraft(peer.ThreadId, "peer draft");
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var panel = new RightPanelTabs { DataContext = vm };
            var host = window = new Window { Width = 1000, Height = 860, Content = panel, DataContext = vm };
            host.Show(); host.Activate();
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => CompleteTracked() && ClippedStatus(), "actual local Changes completes the clipped tracked snapshot");
            Pump(130);
            var largeRow = vm.InspectorDiffFiles.Single(row => row.RelativePath == "large.txt");
            var unseenRow = vm.InspectorDiffFiles.Single(row => row.RelativePath == "unseen.txt");
            Require(largeRow.AddedLines == 4000 && largeRow.RemovedLines == 3000 && largeRow.Lines.Count == 250 &&
                unseenRow.AddedLines == 100 && unseenRow.RemovedLines == 20 && unseenRow.Lines.Count == 120 &&
                vm.InspectorDiffFiles.Sum(row => row.AddedLines) == 4100 &&
                vm.InspectorDiffFiles.Sum(row => row.RemovedLines) == 3020 &&
                !unseenRow.IsExpanded && ShowsTotal() && Durable(),
                "two exact file counts, separate capped body and collapsed second file, actual visible header totals and unchanged Git/SQLite");
            Console.WriteLine("Native captured counts preflight: real independent Git numstat 4000/3000 + 100/20, two actual files, 250-row cap, exact total 4100/3020 and unchanged Git/SQLite.");
            if (indexOnly)
            {
                File.WriteAllBytes(binary, newBinary);
                vm.RefreshDiffFilesCommand.Execute(null);
                WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 3 &&
                    vm.InspectorDiffFiles.Any(row => row.RelativePath == "binary.bin"),
                    "actual tracked binary modification captured before restoration");
                // A stat-cache timestamp distinct from the original checkout is
                // required to reproduce Git's auto-refresh rather than relying
                // on machine-specific subsecond index timestamp resolution.
                System.Threading.Thread.Sleep(1300);
                File.WriteAllBytes(binary, oldBinary);
                Require(index.SequenceEqual(File.ReadAllBytes(indexPath)),
                    "direct same-byte restoration itself does not write the Git index");
                vm.RefreshDiffFilesCommand.Execute(null);
                WaitFor(CompleteTracked, "actual tracked text capture after restoring the binary bytes");
                Pump(200);
                var unchanged = CheckDurable(raw, newLarge, newUnseen, requireRawIndex: false);
                Require(unchanged, "same-byte restore keeps HEAD, staged entries, flags, patch, source, and session unchanged");
                Console.WriteLine("Native captured counts index preflight: real tracked binary modification and same-byte restore, unchanged HEAD, staged entries, flags, patch, source and SQLite.");
                if (!index.SequenceEqual(File.ReadAllBytes(indexPath)))
                    Console.WriteLine("Native captured counts index old outcome: actual read-only pinned patch capture rewrote raw index stat metadata after same-byte restoration.");
                Require(index.SequenceEqual(File.ReadAllBytes(indexPath)),
                    "native captured counts index red: read-only pinned patch capture must preserve raw index bytes after same-byte restoration");
                Console.WriteLine("Native captured counts index accepted: actual pinned patch capture preserves exact raw index bytes after same-byte tracked binary restoration.");
                return;
            }
            if (!NoticeVisible())
                Console.WriteLine("Native captured counts old outcome: exact completed counts and clipped body are visible but the captured-count scope explanation is missing.");
            Require(NoticeVisible(),
                "native captured counts red: the actual completed local clipped tracked preview must explicitly explain that displayed counts include captured patch lines beyond the body");
            Console.WriteLine("Native captured counts positive: mounted passive captured-count explanation accompanies complete tracked counts and separately clipped body.");

            // Real physical whitespace toggle suppresses the raw-count claim;
            // undoing it restores the same untouched captured receipt.
            var toggle = panel.FindControl<ToggleButton>("IgnoreDiffWhitespaceToggle")!;
            Click(host, toggle);
            Require(vm.IgnoreDiffWhitespace && !NoticeVisible() && ReadNotice().Length == 0 && ClippedStatus(),
                "transformed preview cannot claim raw captured counts");
            Click(host, toggle);
            Require(!vm.IgnoreDiffWhitespace && NoticeVisible() && Durable(), "raw preview restores its exact valid receipt");
            Console.WriteLine("Native captured counts whitespace: actual toggle suppresses the captured-raw explanation and restores the same eligible receipt on return.");

            // A synchronous PropertyChanged observer can start a newer request
            // before the old final publication returns. The explanatory
            // receipt must retire immediately and never reappear for mixed
            // captured tracked and untracked data.
            var reentered = false;
            var retiredImmediately = false;
            PropertyChangedEventHandler observer = (_, args) =>
            {
                if (reentered || args.PropertyName != noticeName || ReadNotice().Length == 0) return;
                reentered = true;
                File.WriteAllText(extra, "untracked\n");
                vm.RefreshDiffFilesCommand.Execute(null);
                retiredImmediately = ReadNotice().Length == 0;
            };
            vm.PropertyChanged += observer;
            try
            {
                vm.RefreshDiffFilesCommand.Execute(null);
                Require(ReadNotice().Length == 0, "starting a fresh read retires the prior notice synchronously");
                WaitFor(() => reentered && !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 3 &&
                    vm.InspectorDiffFiles.Any(row => row.RelativePath == "untracked.txt"),
                    "synchronous final publication observer starts and finishes a newer mixed request");
                Pump(200);
                Require(retiredImmediately && ReadNotice().Length == 0 && !NoticeVisible() && ClippedStatus() && Durable(),
                    "old captured explanation cannot overwrite the newer mixed frame");
            }
            finally { vm.PropertyChanged -= observer; }

            // An oversized unread untracked contribution must also refuse the
            // new claim and retain the application's existing unknown count.
            File.WriteAllText(extra, new string('x', 256 * 1024 + 1));
            vm.RefreshDiffFilesCommand.Execute(null);
            WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 3 &&
                vm.DiffTotalAddedLabel == "—" && vm.DiffTotalRemovedLabel.Length == 0 &&
                vm.InspectorDiffFiles.Any(row => row.RelativePath == "untracked.txt" && row.Lines.Count == 0),
                "actual incomplete/unread count");
            Require(!NoticeVisible() && ReadNotice().Length == 0 && Durable(),
                "unknown totals cannot become complete captured counts");
            File.Delete(extra);
            vm.RefreshDiffFilesCommand.Execute(null);
            WaitFor(() => CompleteTracked() && NoticeVisible(), "fresh exact tracked frame restores its own receipt");
            Console.WriteLine("Native captured counts retirement: new request hides synchronously, reentrant mixed/untracked and unread count frames refuse, exact tracked recovery restores.");

            // Binary tracked data in the same capture must not be certified
            // as ordinary text rows with complete numeric counts.
            File.WriteAllBytes(binary, newBinary);
            vm.RefreshDiffFilesCommand.Execute(null);
            WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 3 &&
                vm.InspectorDiffFiles.Any(row => row.RelativePath == "binary.bin"),
                "actual mixed tracked binary and clipped text frame");
            Require(!NoticeVisible() && ReadNotice().Length == 0 && ClippedStatus() &&
                File.ReadAllBytes(binary).SequenceEqual(newBinary), "binary tracked frame cannot claim ordinary captured text count completeness");
            System.Threading.Thread.Sleep(1300);
            File.WriteAllBytes(binary, oldBinary);
            Require(index.SequenceEqual(File.ReadAllBytes(indexPath)),
                "direct binary restore leaves raw index unchanged before product refresh");
            vm.RefreshDiffFilesCommand.Execute(null);
            WaitFor(() => CompleteTracked() && NoticeVisible(), "exact local ordinary text restores receipt after binary recovery");
            Require(Durable(), "binary contrast restoration leaves original captured Git and SQLite state unchanged");
            Console.WriteLine("Native captured counts binary: real mixed binary/text patch refuses ordinary captured-count explanation and exact text-only recovery restores it.");

            // A short complete ordinary patch has no preview clipping, so
            // counts need no beyond-preview explanation.
            File.WriteAllText(large, oldLarge.Replace("old large0", "different large0", StringComparison.Ordinal));
            File.WriteAllText(unseen, oldUnseen);
            vm.RefreshDiffFilesCommand.Execute(null);
            WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 1 &&
                vm.InspectorDiffFiles.Single().AddedLines == 1 && vm.InspectorDiffFiles.Single().RemovedLines == 1 &&
                !ClippedStatus(), "complete short tracked-only refresh removes the clipping condition");
            Require(!NoticeVisible() && ReadNotice().Length == 0 && Git("rev-parse", "HEAD").TrimEnd('\r', '\n') == head &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(root, ".git", "index"))) &&
                reader.ReadComposerDraft(thread.ThreadId) == draft && reader.ReadComposerDraft(peer.ThreadId) == "peer draft" &&
                reader.GetThread(thread.ThreadId)!.Turns.Count == 0 && reader.ReadComposerQueue().Count == 0,
                "short preview needs no claim and no Git or durable session mutation occurred");
            Console.WriteLine("Native captured counts accepted: exact local complete tracked counts beyond a clipped body, passive mounted scope label and request retirement, no new product read or authority.");

            bool CompleteTracked() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == 2 &&
                vm.InspectorDiffFiles.Any(row => row.RelativePath == "large.txt" && row.AddedLines == 4000 &&
                    row.RemovedLines == 3000 && row.Lines.Count == 250) &&
                vm.InspectorDiffFiles.Any(row => row.RelativePath == "unseen.txt" && row.AddedLines == 100 && row.RemovedLines == 20);
            bool ClippedStatus() => vm.InspectorWorkspaceStatus.Contains("行数上限", StringComparison.Ordinal) ||
                vm.InspectorWorkspaceStatus.Contains("reached its line limit", StringComparison.Ordinal);
            string ReadNotice() => vm.GetType().GetProperty(noticeName)?.GetValue(vm) as string ?? "";
            bool NoticeVisible() => panel.FindControl<TextBlock>(noticeName) is { IsEffectivelyVisible: true } label &&
                label.Bounds.Height > 0 && label.Text == ReadNotice() &&
                label.Text is "统计包含超出预览的已捕获差异行。" or "Counts include captured patch lines beyond this preview.";
            bool ShowsTotal()
            {
                var plus = "+" + 4.1.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) + "k";
                var minus = "-" + 3.02.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) + "k";
                return vm.DiffTotalAddedLabel == plus && vm.DiffTotalRemovedLabel == minus &&
                    panel.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible &&
                        ReferenceEquals(label.DataContext, vm) && label.Text == plus) &&
                    panel.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible &&
                        ReferenceEquals(label.DataContext, vm) && label.Text == minus);
            }
            bool Durable() => CheckDurable(raw, newLarge, newUnseen, requireRawIndex: true);
            bool CheckDurable(string expectedPatch, string expectedLarge, string expectedUnseen, bool requireRawIndex)
            {
                var sameHead = Git("rev-parse", "HEAD").TrimEnd('\r', '\n') == head;
                var sameIndexBefore = index.SequenceEqual(File.ReadAllBytes(indexPath));
                var sameStaged = Git("ls-files", "--stage", "-z") == staged;
                var sameFlags = Git("ls-files", "-v", "-z") == flags;
                var samePatch = Git("diff", "--no-ext-diff", "HEAD") == expectedPatch;
                var sameIndexAfter = index.SequenceEqual(File.ReadAllBytes(indexPath));
                var sameSources = File.ReadAllText(large) == expectedLarge &&
                    File.ReadAllText(unseen) == expectedUnseen && File.ReadAllBytes(binary).SequenceEqual(oldBinary);
                var sameDrafts = reader.ReadComposerDraft(thread.ThreadId) == draft &&
                    reader.ReadComposerDraft(peer.ThreadId) == "peer draft";
                var sameTurns = reader.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                    reader.GetThread(peer.ThreadId)!.Turns.Count == 0;
                var sameQueue = reader.ReadComposerQueue().Count == 0;
                var sameThread = vm.ActiveThread?.ThreadId == thread.ThreadId;
                Console.WriteLine($"Native captured counts durable diagnostics: HEAD={sameHead} rawIndexBefore={sameIndexBefore} staged={sameStaged} flags={sameFlags} patch={samePatch} rawIndexAfter={sameIndexAfter} sources={sameSources} drafts={sameDrafts} turns={sameTurns} queue={sameQueue} active={sameThread}.");
                return sameHead && (!requireRawIndex || sameIndexBefore && sameIndexAfter) &&
                    sameStaged && sameFlags && samePatch && sameSources && sameDrafts && sameTurns && sameQueue && sameThread;
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        static string Lines(string prefix, int count) => string.Concat(Enumerable.Range(0, count)
            .Select(number => prefix + number.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n"));
        string Git(params string[] args)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
            // Independent comparison must not itself refresh Git's index
            // stat cache, even with optional locks disabled.
            if (args.Length > 0 && args[0] == "diff")
            {
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add("diff.autoRefreshIndex=false");
                start.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            }
            foreach (var arg in args) start.ArgumentList.Add(arg);
            start.Environment["GIT_ALLOW_PROTOCOL"] = "";
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            start.Environment["LC_ALL"] = "C";
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Require(process.ExitCode == 0, "disposable local Git count fixture: " + stderr);
            return stdout;
        }
    }
}
