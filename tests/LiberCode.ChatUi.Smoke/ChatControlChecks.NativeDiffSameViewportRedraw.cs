using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffSameViewportRedraw()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-same-viewport-diff-");
        var names = Enumerable.Range(1, 8).Select(i => $"fixture-{i:D2}.txt").ToArray();
        var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine());
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(root.FullName, ".git", "no-hooks"));
            foreach (var name in names) File.WriteAllText(Path.Combine(root.FullName, name), "base " + name + "\n");
            Git("add", "--", ".");
            Git("commit", "-qm", "fixture");
            foreach (var name in names) File.WriteAllText(Path.Combine(root.FullName, name), "work " + name + "\n");
            var originalDiff = Git("diff", "--no-ext-diff", "HEAD");
            var originalIndex = File.ReadAllBytes(Path.Combine(root.FullName, ".git", "index"));
            Require(AddLocalProjectFixture(vm, root.FullName) is null, "fixture activates actual local Git Changes");
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => vm.IsDiffTab && !vm.IsDiffLoading &&
                vm.InspectorDiffFiles.Select(file => file.RelativePath).SequenceEqual(names), "same-viewport witness has eight real Git files");
            var files = vm.InspectorDiffFiles.ToArray();
            foreach (var file in files.Where(file => !file.IsExpanded)) vm.ToggleDiffFileExpandedCommand.Execute(file);
            var panel = new RightPanelTabs { Width = 760, DataContext = vm };
            var scroll = panel.FindControl<ScrollViewer>("InspectorDiffScroll")!;
            var loading = panel.FindControl<TextBlock>("DiffBodyLoadingStatus")!;
            var passField = typeof(RightPanelTabs).GetField("_diffBodyPass", hidden)!;
            var presentRows = typeof(DiffFileGroupViewModel).GetProperty("PresentedRows")!;
            var window = new Window { Width = 810, Height = 1080, Content = panel };
            var bodyPublications = new List<DiffFileGroupViewModel>();
            var passEntries = new List<(object Token, int Remaining)>();
            var passExits = new List<int>();
            var inRangeOnAdmission = new List<bool>();
            var layouts = 0;
            scroll.LayoutUpdated += (_, _) => layouts++;
            loading.PropertyChanged += (_, args) =>
            {
                if (args.Property != Visual.IsVisibleProperty) return;
                if (loading.IsVisible)
                {
                    var token = passField.GetValue(panel);
                    Require(token is not null, "the native loading indicator identifies a reserved layout pass");
                    passEntries.Add((token!, Remaining()));
                    inRangeOnAdmission.Add(AllHeadersInRange(files.Where(file => !IsPresented(file))));
                }
                else passExits.Add(Remaining());
            };
            foreach (var file in files)
                file.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == "PresentedRows" && IsPresented(file)) bodyPublications.Add(file);
                };

            try
            {
                window.Show();
                // Public Avalonia API: process rendering/layout priorities while
                // the real product's Background-priority body callback stays queued.
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Render);
                panel.UpdateLayout();
                Require(loading.IsVisible && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(loading)) &&
                    passEntries.Count == 1 && passEntries[0].Remaining == 8 && Remaining() == 8 &&
                    AllHeadersInRange() && bodyPublications.Count == 0,
                    "one native loading reservation is visible and all eight actual files are in range but unpresented");
                var firstToken = passEntries[0].Token;
                var offset = scroll.Offset;
                for (var repeat = 0; repeat < 3; repeat++)
                {
                    var before = layouts;
                    panel.Width += 5;
                    panel.UpdateLayout(); // an independent actual parent layout, not three coalesced assignments
                    Require(layouts > before && AllHeadersInRange() && scroll.Offset == offset &&
                        loading.IsVisible && ReferenceEquals(firstToken, passField.GetValue(panel)) &&
                        passEntries.Count == 1 && passExits.Count == 0 && Remaining() == 8 && bodyPublications.Count == 0,
                        "each distinct real parent layout retains the same single pending eight-file pass");
                }

                WaitFor(() => Remaining() == 0 && !loading.IsVisible,
                    "releasing the real dispatcher lets the next in-range batch run automatically without scrolling");
                try
                {
                    Require(scroll.Offset == offset && passEntries.Select(entry => entry.Remaining).SequenceEqual([8, 4]) &&
                        passExits.SequenceEqual([4, 0]) && !ReferenceEquals(firstToken, passEntries[1].Token) &&
                        bodyPublications.SequenceEqual(files) && bodyPublications.Distinct().Count() == 8 &&
                        inRangeOnAdmission.SequenceEqual([true, true]) && Git("diff", "--no-ext-diff", "HEAD") == originalDiff &&
                        originalIndex.SequenceEqual(File.ReadAllBytes(Path.Combine(root.FullName, ".git", "index"))),
                        "exactly one 8-to-4 load and one automatic same-offset 4-to-0 load publish the eight real bodies once");
                }
                catch (InvalidOperationException error)
                {
                    var viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>()
                        .FirstOrDefault(item => ReferenceEquals(item.TemplatedParent, scroll));
                    var rows = scroll.GetVisualDescendants().OfType<StackPanel>()
                        .Where(row => row.Name == "DiffChangeFileRow" && row.DataContext is DiffFileGroupViewModel)
                        .Select(row =>
                        {
                            var file = (DiffFileGroupViewModel)row.DataContext!;
                            var y = viewport is null ? null : row.TranslatePoint(default, viewport)?.Y;
                            return $"{file.RelativePath}:y={y}/h={row.Bounds.Height}/arranged={row.IsArrangeValid}";
                        });
                    var entryCounts = string.Join(",", passEntries.Select(entry => entry.Remaining));
                    var exitCounts = string.Join(",", passExits);
                    var order = string.Join(",", bodyPublications.Select(file => file.RelativePath));
                    var expectedOrder = string.Join(",", files.Select(file => file.RelativePath));
                    var freshToken = passEntries.Count >= 2 && !ReferenceEquals(firstToken, passEntries[1].Token);
                    var diffSame = Git("diff", "--no-ext-diff", "HEAD") == originalDiff;
                    var indexSame = originalIndex.SequenceEqual(File.ReadAllBytes(Path.Combine(root.FullName, ".git", "index")));
                    throw new InvalidOperationException(
                        $"Same-viewport diagnostics: beforeOffset={offset}, afterOffset={scroll.Offset}, viewport={viewport?.Bounds.Height}; " +
                        $"entries=[{entryCounts}], exits=[{exitCounts}], freshSecondToken={freshToken}, inRangeOnAdmission=[{string.Join(",", inRangeOnAdmission)}]; " +
                        $"actual=[{order}], expected=[{expectedOrder}], unique={bodyPublications.Distinct().Count()}; " +
                        $"bounds=[{string.Join(",", rows)}], diffSame={diffSame}, indexSame={indexSame}.", error);
                }
                Console.WriteLine("Native Changes: one held observer reservation across three actual redraws, next batch same offset.");
            }
            finally { window.Close(); }

            bool IsPresented(DiffFileGroupViewModel file) =>
                presentRows.GetValue(file) is System.Collections.IEnumerable rows && rows.Cast<object>().Any();
            int Remaining() => files.Count(file => !IsPresented(file));
            bool AllHeadersInRange(IEnumerable<DiffFileGroupViewModel>? required = null)
            {
                var viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>()
                    .First(item => ReferenceEquals(item.TemplatedParent, scroll));
                return (required ?? files).All(file => scroll.GetVisualDescendants().OfType<StackPanel>().SingleOrDefault(row =>
                        row.Name == "DiffChangeFileRow" && ReferenceEquals(row.DataContext, file) && row.IsArrangeValid) is { } actual &&
                    actual.TranslatePoint(default, viewport) is { } at &&
                    at.Y >= 0 && at.Y < viewport.Bounds.Height && actual.Bounds.Height > 0);
            }
            string Git(params string[] args)
            {
                var info = new ProcessStartInfo("git") { WorkingDirectory = root.FullName, RedirectStandardOutput = true,
                    RedirectStandardError = true, UseShellExecute = false };
                info.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
                info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                foreach (var arg in args) info.ArgumentList.Add(arg);
                using var process = Process.Start(info)!;
                var output = process.StandardOutput.ReadToEnd();
                var error = process.StandardError.ReadToEnd();
                Require(process.WaitForExit(3000) && process.ExitCode == 0, "isolated real Git command succeeds: " + error);
                return output.TrimEnd('\r','\n');
            }
        }
        finally
        {
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            root.Delete(recursive: true);
        }
    }
}
