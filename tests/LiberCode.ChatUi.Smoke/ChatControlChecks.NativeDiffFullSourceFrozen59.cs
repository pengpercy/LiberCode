using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen apps/web/src/lib/diffFileContents.test.ts:59. Verify the
    // exact native complete file contents through the actual Changes entry.
    internal static void NativeDiffFullSourceFrozen59()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "diff-full-frozen-59", relative = "src/file01.ts";
        const string draft = "Independent unsent review draft";
        var fixture = Directory.CreateTempSubdirectory("lc-diff-full-frozen59-");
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
            var path = Path.Combine(root, "src", "file01.ts");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var before = string.Concat(Enumerable.Range(1, 40).Select(i => $"line {i}\n"));
            var after = before.Replace("line 30\n", "line 30 changed\n", StringComparison.Ordinal);
            File.WriteAllText(path, before);
            Git("add", "--", relative);
            Git("commit", "-qm", "frozen original");
            var head = Git("rev-parse", "HEAD").TrimEnd('\r', '\n');
            var index = File.ReadAllBytes(Path.Combine(root, ".git", "index"));
            File.WriteAllText(path, after);
            var patch = Git("diff", "--no-ext-diff", "HEAD", "--", relative);
            const string hunkRows = " line 27\n line 28\n line 29\n-line 30\n+line 30 changed\n line 31\n line 32\n line 33\n";
            var actualHunk = patch.IndexOf("@@ ", StringComparison.Ordinal);
            var hunkBody = actualHunk < 0 ? -1 : patch.IndexOf('\n', actualHunk);
            Require(patch.StartsWith("diff --git a/src/file01.ts b/src/file01.ts\n", StringComparison.Ordinal) &&
                patch.Contains("\n--- a/src/file01.ts\n+++ b/src/file01.ts\n", StringComparison.Ordinal) &&
                actualHunk >= 0 && hunkBody > actualHunk &&
                (patch[actualHunk..hunkBody] is "@@ -27,7 +27,7 @@" or "@@ -27,7 +27,7 @@ line 26") &&
                patch[(hunkBody + 1)..] == hunkRows,
                "independent real Git produces the exact frozen path and all eight partial hunk rows");

            var db = Path.Combine(fixture.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Fixture", "Exact complete diff source", Selection);
            var peer = store.CreateThread(project, "Fixture", "Peer", Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            store.WriteComposerDraft(peer.ThreadId, "peer draft");
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var panel = new RightPanelTabs { DataContext = vm };
            var host = window = new Window { Width = 1000, Height = 850, Content = panel, DataContext = vm };
            host.Show(); host.Activate();
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => !vm.IsDiffLoading && vm.IsDiffTab && vm.InspectorDiffFiles.Count == 1 &&
                vm.InspectorDiffFiles.Single().RelativePath == relative &&
                vm.InspectorDiffFiles.Single().Lines.Count == 8 &&
                vm.InspectorDiffFiles.Single().Lines.Any(line => line.Source == "line 30 changed"),
                "actual local Changes mounts the frozen partial tracked hunk");
            var row = vm.InspectorDiffFiles.Single();
            Require(row.IsExpanded && row.OffersFullVersions && row.FullVersions is null &&
                row.AddedLines == 1 && row.RemovedLines == 1 &&
                row.Lines.Select(line => line.Marker + line.Number + ":" + line.Source).SequenceEqual(
                    [" 27:line 27", " 28:line 28", " 29:line 29", "-30:line 30", "+30:line 30 changed",
                     " 31:line 31", " 32:line 32", " 33:line 33"]) && Durable(),
                "exact native source positions and one-line replacement already exist before requesting complete versions");
            Button? mounted = null;
            WaitFor(() => (mounted = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "OpenDiffVersionsButton" && button.IsEffectivelyVisible &&
                ReferenceEquals(button.DataContext, row) && button.IsEffectivelyEnabled)) is not null,
                "the exact current frozen file renders its complete-source action");
            var open = mounted!;
            open.BringIntoView();
            WaitFor(() => open.IsEffectivelyVisible && open.IsEffectivelyEnabled &&
                open.Bounds is { Width: > 0, Height: > 0 } &&
                host.InputHitTest(Center(open, host)) is Visual hit && (ReferenceEquals(hit, open) || open.IsVisualAncestorOf(hit)),
                "real physical complete-source action has an exact live hit target");
            Console.WriteLine("Native full source frozen59 preflight: exact src/file01.ts partial hunk 27–33, actual one-line replacement and physical source button.");
            Click(host, open);
            WaitFor(() => !row.IsReadingFullVersions && row.FullVersions is { } versions &&
                versions.OldContents == before && versions.NewContents == after &&
                VisibleVersion("DiffOldVersionText") == before && VisibleVersion("DiffNewVersionText") == after,
                "the actual mounted complete old/new panes match the original forty lines and exactly edited line thirty");
            Require(ReferenceEquals(vm.InspectorDiffFiles.Single(), row) && row.ShowsFullVersions &&
                !row.IsFullVersionSourceStale && row.FullVersions is { } settled &&
                settled.OldContents.EndsWith('\n') && settled.NewContents.EndsWith('\n') && Durable(),
                "both native sides preserve exact LF and same current owner, no source/index/Git or draft mutation");
            Console.WriteLine("Native full source frozen59 accepted: actual exact 40-line old/new contents reproduce frozen line30 patch, native physical full-source panes and Git/SQLite unchanged.");

            string? VisibleVersion(string name) => panel.GetVisualDescendants().OfType<TextBox>()
                .SingleOrDefault(text => text.Name == name && ReferenceEquals(text.DataContext, row) &&
                    text.IsEffectivelyVisible && text.Bounds.Height > 0)?.Text;
            bool Durable() => Git("rev-parse", "HEAD").TrimEnd('\r', '\n') == head &&
                index.SequenceEqual(File.ReadAllBytes(Path.Combine(root, ".git", "index"))) &&
                Git("diff", "--no-ext-diff", "HEAD", "--", relative) == patch &&
                File.ReadAllText(path) == after && !File.Exists(Path.Combine(root, ".git", "FETCH_HEAD")) &&
                reader.ReadComposerDraft(thread.ThreadId) == draft && reader.ReadComposerDraft(peer.ThreadId) == "peer draft" &&
                reader.GetThread(thread.ThreadId)!.Turns.Count == 0 && reader.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                reader.ReadComposerQueue().Count == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId;
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        string Git(params string[] args)
        {
            var info = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) info.ArgumentList.Add(arg);
            info.Environment["GIT_ALLOW_PROTOCOL"] = "";
            info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            info.Environment["LC_ALL"] = "C";
            using var child = Process.Start(info)!;
            var output = child.StandardOutput.ReadToEnd();
            var error = child.StandardError.ReadToEnd();
            child.WaitForExit();
            Require(child.ExitCode == 0, "disposable local Git fixture: " + error);
            return output;
        }
    }
}
