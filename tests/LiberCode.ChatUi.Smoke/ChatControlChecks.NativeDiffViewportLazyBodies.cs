using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDiffViewportLazyBodies()
    {
        // Frozen apps/web/src/components/diffs/DiffFileLoadingBoundary.browser.test.tsx:32 (7376893988d63c59).
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-diff-body-viewport-");
        var names = Enumerable.Range(0, 28).Select(i => $"change-{i:D2}.txt").ToArray();
        var preceding = Enumerable.Range(0, 12).Select(i => $"anchor-shift-{i:D2}.txt").ToArray();
        var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine());
        try
        {
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.autocrlf", "false");
            Git("config", "core.hooksPath", Path.Combine(fixture.FullName, ".git", "no-hooks"));
            foreach (var name in names.Concat(preceding)) File.WriteAllText(Path.Combine(fixture.FullName, name), "base " + name + "\n");
            Git("add", "--", ".");
            Git("commit", "-qm", "fixture base");
            foreach (var name in names) File.WriteAllText(Path.Combine(fixture.FullName, name), "work " + name + "\n");
            var head = Git("rev-parse", "HEAD");
            Git("branch", "reading-a", head);
            Git("branch", "reading-b", head);
            var patch = Git("diff", "--no-ext-diff", "HEAD");
            var index = File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"));
            Require(AddLocalProjectFixture(vm, fixture.FullName) is null, "the real temporary checkout owns Changes");
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.SelectInspectorTabCommand.Execute("Diff");
            WaitFor(() => vm.IsDiffTab && !vm.IsDiffLoading &&
                vm.InspectorDiffFiles.Select(file => file.RelativePath).SequenceEqual(names),
                "real local Git compare returned all twenty-eight compact text patches");
            var initial = vm.InspectorDiffFiles.ToArray();
            foreach (var file in initial.Where(file => !file.IsExpanded)) vm.ToggleDiffFileExpandedCommand.Execute(file);
            Require(initial.All(file => file.IsExpanded && file.Lines.Any(line => line.Source.StartsWith("work ", StringComparison.Ordinal))),
                "all actual expanded headers already have real patch metadata before the view mounts");

            var panel = new RightPanelTabs { DataContext = vm };
            var scroll = panel.FindControl<ScrollViewer>("InspectorDiffScroll")!;
            var window = new Window { Width = 780, Height = 464, Content = panel };
            var publications = new List<DiffFileGroupViewModel>();
            var trackPublications = true;
            var pending = panel.FindControl<TextBlock>("DiffBodyLoadingStatus");
            var boundedPasses = new List<int>();
            var currentPassCount = 0;
            if (pending is not null) pending.PropertyChanged += (_, args) =>
            {
                if (args.Property != Visual.IsVisibleProperty || pending.IsVisible || currentPassCount == 0) return;
                boundedPasses.Add(currentPassCount);
                currentPassCount = 0;
            };
            var redraws = 0;
            foreach (var file in initial)
                file.PropertyChanged += (_, args) =>
                {
                    if (!trackPublications || args.PropertyName != "PresentedRows" || PresentedCount(file) == 0) return;
                    Require(pending?.IsVisible == true, "each accepted body belongs to a real visible loading pass");
                    publications.Add(file);
                    currentPassCount++;
                    if (redraws == 0)
                    {
                        // Actual parent changes create real layout redraw requests while the first batch is pending.
                        window.Width += 2;
                        window.Width += 3;
                        window.Width += 5;
                        redraws = 3;
                    }
                };

            try
            {
                window.Show();
                WaitFor(() => scroll.Viewport.Height > 150 && FileRow(names[0]) is { } first &&
                    Intersects(first) && Body(first).Length > 0 && FileRow(names[^1]) is { } far && !Intersects(far),
                    "mounted native compare paints actual near diff and sees a genuinely offscreen far header");
                var far = FileRow(names[^1])!;
                Require(Body(far).Length == 0,
                    "W1035 red: an expanded real Changes file outside the native viewport must not materialize its patch body.");
                Require(publications.Count >= 1 && publications.Count < initial.Length && redraws == 3 && publications.Distinct().Count() == publications.Count,
                    "parent redraws do not enqueue duplicate accepted near patch bodies");

                try
                {
                    WaitFor(() =>
                    {
                        if (FileRow(names[^1]) is not { IsArrangeValid: true } target ||
                            NativeViewport() is not { IsArrangeValid: true } viewport ||
                            target.TranslatePoint(default, viewport) is not { } top) return false;
                        if (!IntersectsNative(target))
                        {
                            // Earlier bodies can increase the content extent after the
                            // first scroll. Aim at the live header in the actual clip.
                            var offset = Math.Clamp(scroll.Offset.Y + top.Y - viewport.Bounds.Height / 2,
                                0, scroll.ScrollBarMaximum.Y);
                            if (Math.Abs(offset - scroll.Offset.Y) >= .5)
                                scroll.Offset = new Vector(scroll.Offset.X, offset);
                            return false;
                        }
                        return Body(target).Any(row => row.DataContext is DiffLine { Source: var source } &&
                            source == "work " + names[^1]);
                    }, "scrolling into range mounts exactly the requested far patch body");
                }
                catch (InvalidOperationException error)
                {
                    var final = FileRow(names[^1]);
                    var viewport = NativeViewport();
                    var y = final is not null && viewport is not null ? final.TranslatePoint(default, viewport)?.Y : null;
                    throw new InvalidOperationException(
                        $"Far native viewport: offset={scroll.Offset.Y}, max={scroll.ScrollBarMaximum.Y}, y={y}, " +
                        $"viewport={viewport?.Bounds.Height}, pending={pending?.IsVisible}, presented={PresentedCount(initial[^1])}.", error);
                }
                Require(publications.Count(file => ReferenceEquals(file, initial[^1])) == 1 &&
                    initial.Zip(vm.InspectorDiffFiles).All(pair => ReferenceEquals(pair.First, pair.Second)),
                    "the same comparison materializes the far real row once without replacing diff identities");
                WaitFor(() => pending?.IsVisible == false, "the current queued body pass has settled");
                Require(boundedPasses.Count >= 2 && boundedPasses.All(count => count is >= 1 and <= 4) &&
                    publications.Distinct().Count() == publications.Count,
                    "actual loading passes accept at most four distinct bodies each, including the next in-range batch");

                // Move an untouched real header into range and switch to Files in the same
                // layout notification, after the production observer queued the callback.
                var untouched = initial.FirstOrDefault(file => PresentedCount(file) == 0 &&
                    FileRow(file.RelativePath) is { } row && !Intersects(row));
                Require(untouched is not null, "a real middle patch was still unmaterialized after the top and bottom passes");
                var neverShown = FileRow(untouched!.RelativePath)!;
                var headerY = neverShown.TranslatePoint(default, scroll)!.Value.Y;
                var accepted = publications.Count;
                var retireOnLayout = false;
                scroll.LayoutUpdated += (_, _) =>
                {
                    if (retireOnLayout || pending?.IsVisible != true || !Intersects(neverShown) ||
                        PresentedCount(untouched) != 0) return;
                    retireOnLayout = true;
                    vm.SelectInspectorTabCommand.Execute("Files");
                };
                scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(scroll.Offset.Y + headerY - 32, 0, scroll.ScrollBarMaximum.Y));
                WaitFor(() => retireOnLayout && !vm.IsDiffTab, "real navigation retires a compare with an explicitly queued in-range body");
                Pump(150);
                Require(pending?.IsVisible == false && publications.Count == accepted && PresentedCount(untouched) == 0 &&
                    Git("rev-parse", "HEAD") == head && Git("diff", "--no-ext-diff", "HEAD") == patch &&
                    index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                    !File.Exists(Path.Combine(fixture.FullName, ".git", "FETCH_HEAD")),
                    "retired view cannot accept queued old bodies or change Git refs, index, source or network");
                trackPublications = false;
                VerifyLazyReadingAnchor();
                VerifyComparisonReadingIsolation();
                Console.WriteLine("Native Changes: real viewport laziness, retired publication fence, lazy anchor and per-comparison reading memory.");

                void VerifyComparisonReadingIsolation()
                {
                    var unchangedPatch = Git("diff", "--no-ext-diff", "HEAD");
                    var current = (RightPanelTabs)window.Content!;
                    Pick(current, "reading-a");
                    var first = current.FindControl<ScrollViewer>("InspectorDiffScroll")!;
                    WaitFor(() => first.IsArrangeValid && first.ScrollBarMaximum.Y > 440,
                        "range A mounts enough exact rows for a genuine nonzero saved reading position");
                    first.Offset = new Vector(first.Offset.X, 210);
                    WaitFor(() => first.Offset.Y is >= 200 and <= 220 && ReadSaved() is >= 200 and <= 220,
                        "ordinary scrolling records range A's distinctive offset");
                    var a = first.Offset.Y;

                    Pick(current, "reading-b");
                    current = Remount(current);
                    var other = current.FindControl<ScrollViewer>("InspectorDiffScroll")!;
                    WaitFor(() => other.IsArrangeValid && other.ScrollBarMaximum.Y > 440 &&
                        other.GetVisualDescendants().OfType<StackPanel>().Any(row =>
                            row.Name == "DiffChangeFileRow" && row.DataContext is DiffFileGroupViewModel file &&
                            file.RelativePath == names[^1] && row.IsEffectivelyVisible), "range B genuinely mounts all comparison rows");
                    Pump(180);
                    Require(other.Offset.Y < 3,
                        "native Changes comparison reading scope red: range B cannot inherit range A's position even with the same checkout and rows");
                    other.Offset = new Vector(other.Offset.X, 390);
                    WaitFor(() => other.Offset.Y is >= 380 and <= 400 && ReadSaved() is >= 380 and <= 400,
                        "ordinary scrolling records range B's own different offset");
                    var b = other.Offset.Y;

                    Pick(current, "reading-a");
                    current = Remount(current);
                    WaitFor(() => Math.Abs(current.FindControl<ScrollViewer>("InspectorDiffScroll")!.Offset.Y - a) < 3,
                        "native Changes comparison reading scope red: returning to range A restores its own earlier reading location");
                    Pick(current, "reading-b");
                    current = Remount(current);
                    WaitFor(() => Math.Abs(current.FindControl<ScrollViewer>("InspectorDiffScroll")!.Offset.Y - b) < 3,
                        "returning to range B restores its independent earlier reading location");
                    Require(Git("rev-parse", "HEAD", "reading-a", "reading-b") == string.Join("\n", head, head, head) &&
                        Git("diff", "--no-ext-diff", "HEAD") == unchangedPatch &&
                        index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                        !File.Exists(Path.Combine(fixture.FullName, ".git", "FETCH_HEAD")),
                        "changing comparison and restoring reading position never modifies references, source, checkout, index or network state");

                    double ReadSaved()
                    {
                        var type = typeof(MainWindowViewModel);
                        var property = type.GetProperty("CurrentDiffReadingMemoryScope", hidden) ??
                            type.GetProperty("CurrentDiffReadingScope", hidden);
                        if (property?.GetValue(vm) is not { } scope) return 0;
                        var value = type.GetMethod("GetDiffReadingPosition", hidden)!.Invoke(vm, [scope]);
                        return value?.GetType().GetProperty("Offset")?.GetValue(value) is double offset ? offset : 0;
                    }

                    RightPanelTabs Remount(RightPanelTabs previous)
                    {
                        window.Content = null;
                        WaitFor(() => !previous.IsAttachedToVisualTree(), "the earlier comparison viewport is physically unmounted");
                        var replacement = new RightPanelTabs { DataContext = vm };
                        window.Content = replacement;
                        return replacement;
                    }

                    void Pick(RightPanelTabs view, string name)
                    {
                        var trigger = view.FindControl<Button>("DiffCompareTargetButton")!;
                        var flyout = (Flyout)trigger.Flyout!;
                        var content = (StackPanel)flyout.Content!;
                        var entry = content.Children.OfType<TextBox>().Single();
                        var list = (ItemsControl)content.Children.OfType<ScrollViewer>().Single().Content!;
                        WaitFor(() => trigger.IsEffectivelyVisible && trigger.Bounds.Width > 0, "the current compare control is mounted");
                        Click(window, trigger, 150);
                        WaitFor(() => flyout.IsOpen && entry.IsFocused && list.Items.Count >= 3,
                            "a physical click opens the reference picker and loads actual local Git refs");
                        var host = TopLevel.GetTopLevel(entry)!;
                        host.KeyTextInput(name);
                        var expected = "refs/heads/" + name;
                        Button? option = null;
                        WaitFor(() => entry.Text == name && list.Items.OfType<GitDiffBaseReference>() is var choices &&
                            choices.Take(2).ToArray() is [{ FullName: var fullName }] && fullName == expected &&
                            (option = list.GetVisualDescendants().OfType<Button>().FirstOrDefault(choice =>
                                choice.IsEffectivelyVisible && choice.Bounds.Width > 0 &&
                                choice.DataContext is GitDiffBaseReference actual && actual.FullName == expected)) is not null,
                            "physical text filters one unique mounted reference for the same checkout");
                        host = TopLevel.GetTopLevel(option!)!;
                        var center = option!.TranslatePoint(new Point(option.Bounds.Width / 2, option.Bounds.Height / 2), host)!.Value;
                        Require(host.InputHitTest(center) is Visual hit &&
                            (ReferenceEquals(hit, option) || option.IsVisualAncestorOf(hit)),
                            "the actual pointer target is the selected local comparison reference");
                        host.MouseMove(center);
                        host.MouseDown(center, MouseButton.Left);
                        host.MouseUp(center, MouseButton.Left);
                        WaitFor(() => !flyout.IsOpen && vm.DiffCompareRef == name && !vm.IsDiffLoading &&
                            vm.InspectorDiffFiles.Count == names.Length + preceding.Length &&
                            typeof(MainWindowViewModel).GetProperty("HasCurrentDiffReadingRows", hidden)?.GetValue(vm) is true,
                            "physical reference selection publishes the complete comparison");
                    }
                }

                void VerifyLazyReadingAnchor()
                {
                    const string marker = "+";
                    var name = names[14];
                    var expectedText = "work " + name;
                    vm.SelectInspectorTabCommand.Execute("Diff");
                    WaitFor(() => vm.IsDiffTab && !vm.IsDiffLoading &&
                        vm.InspectorDiffFiles.Any(file => file.RelativePath == name) &&
                        FileRow(name) is not null, "same actual Changes viewport is available again after retirement");
                    var model = vm.InspectorDiffFiles.Single(file => file.RelativePath == name);
                    if (!model.IsExpanded) vm.ToggleDiffFileExpandedCommand.Execute(model);
                    try
                    {
                        WaitFor(() =>
                        {
                            if (FileRow(name) is not { IsArrangeValid: true } target ||
                                NativeViewport() is not { IsArrangeValid: true } viewport ||
                                target.TranslatePoint(default, viewport) is not { } top) return false;
                            if (!IntersectsNative(target))
                            {
                                AlignCurrentY(top.Y, viewport.Bounds.Height / 3);
                                return false;
                            }
                            return ExactLine(scroll) is not null && pending?.IsVisible == false;
                        }, "the exact middle file's lazy body is actually mounted and settled before saving reading position");
                        WaitFor(() =>
                        {
                            if (ExactLine(scroll)?.TranslatePoint(default, scroll) is not { } at) return false;
                            // The saved anchor is the first partially visible numbered line.
                            // Place the addition just over the top edge so the preceding deletion
                            // does not own the anchor by its last few visible pixels.
                            if (at.Y is >= -2 and <= -.5) return SavedAnchorIsExact();
                            AlignCurrentY(at.Y, -1);
                            return false;
                        }, "ordinary native scrolling records the exact visible addition, not just a pixel offset");
                    }
                    catch (InvalidOperationException error)
                    {
                        var current = FileRow(name);
                        var viewport = NativeViewport();
                        var headerY = current is not null && viewport is not null
                            ? current.TranslatePoint(default, viewport)?.Y : null;
                        var lineY = ExactLine(scroll)?.TranslatePoint(default, scroll)?.Y;
                        throw new InvalidOperationException(
                            $"Middle native viewport for {name}: offset={scroll.Offset.Y}, max={scroll.ScrollBarMaximum.Y}, " +
                            $"headerY={headerY}, lineY={lineY}, viewport={viewport?.Bounds.Height}, " +
                            $"expanded={model.IsExpanded}, pending={pending?.IsVisible}, presented={PresentedCount(model)}, " +
                            $"saved={SavedAnchorIsExact()}, recorded={ReadSavedAnchor()}.", error);
                    }
                    void AlignCurrentY(double current, double desired)
                    {
                        var offset = Math.Clamp(scroll.Offset.Y + current - desired, 0, scroll.ScrollBarMaximum.Y);
                        if (Math.Abs(offset - scroll.Offset.Y) >= .5)
                            scroll.Offset = new Vector(scroll.Offset.X, offset);
                    }
                    var top = ExactLine(scroll)!.TranslatePoint(default, scroll)!.Value.Y;
                    var oldOffset = scroll.Offset.Y;

                    window.Content = null;
                    WaitFor(() => !panel.IsAttachedToVisualTree(), "old comparison view is actually unmounted before source refresh");
                    foreach (var entry in preceding)
                        File.AppendAllText(Path.Combine(fixture.FullName, entry), "new preceding change\n");
                    File.AppendAllText(Path.Combine(fixture.FullName, name), "new second line after the retained anchor\n");
                    vm.RefreshDiffFilesCommand.Execute(null);
                    WaitFor(() => !vm.IsDiffLoading && vm.InspectorDiffFiles.Count == names.Length + preceding.Length &&
                        vm.InspectorDiffFiles.Single(file => file.RelativePath == name) is { } latest &&
                        !ReferenceEquals(latest, model) && latest.IsExpanded,
                        "same compare reload has real new preceding file headers and a new expanded target patch identity");
                    var fresh = vm.InspectorDiffFiles.Single(file => file.RelativePath == name);
                    Require(PresentedCount(fresh) == 0 && SavedAnchorIsExact(),
                        "the fresh exact real file is not yet mounted but its saved line anchor still belongs to the same scope");
                    var latestPatch = Git("diff", "--no-ext-diff", "HEAD");
                    var remount = new RightPanelTabs { DataContext = vm };
                    window.Content = remount;
                    var nextScroll = remount.FindControl<ScrollViewer>("InspectorDiffScroll")!;
                    WaitFor(() => ExactLine(nextScroll)?.TranslatePoint(default, nextScroll) is { } at &&
                        Math.Abs(at.Y - top) < 3 && nextScroll.Offset.Y > oldOffset + 50,
                        "W1035 anchor: an unmaterialized exact source line restores at the same viewport y despite invalid old pixels");
                    Require(Git("rev-parse", "HEAD") == head && Git("diff", "--no-ext-diff", "HEAD") == latestPatch &&
                        index.SequenceEqual(File.ReadAllBytes(Path.Combine(fixture.FullName, ".git", "index"))) &&
                        File.ReadAllText(Path.Combine(fixture.FullName, name)) == expectedText + "\nnew second line after the retained anchor\n",
                        "lazy reading restoration makes no additional Git or working-file changes");

                    Grid? ExactLine(ScrollViewer view) => view.GetVisualDescendants().OfType<Grid>().SingleOrDefault(row =>
                        row.Name == "DiffChangeLineRow" && row.IsEffectivelyVisible &&
                        row.DataContext is DiffLine { Marker: marker, Number: "1" } match && match.Source == expectedText &&
                        row.GetVisualAncestors().OfType<StackPanel>().Any(group =>
                            group.Name == "DiffChangeFileRow" && group.DataContext is DiffFileGroupViewModel actual &&
                            actual.RelativePath == name));
                    object? ReadSavedAnchor()
                    {
                        var type = typeof(MainWindowViewModel);
                        var scope = (type.GetProperty("CurrentDiffReadingMemoryScope", hidden) ??
                            type.GetProperty("CurrentDiffReadingScope", hidden))?.GetValue(vm);
                        if (scope is null) return null;
                        var position = typeof(MainWindowViewModel).GetMethod("GetDiffReadingPosition", hidden)!.Invoke(vm, [scope]);
                        return position?.GetType().GetProperty("Anchor")?.GetValue(position);
                    }
                    bool SavedAnchorIsExact()
                    {
                        var saved = ReadSavedAnchor();
                        object? Value(string property) => saved?.GetType().GetProperty(property)?.GetValue(saved);
                        return Equals(Value("Path"), name) && Equals(Value("Number"), "1") && Equals(Value("Marker"), marker);
                    }
                }

            }
            finally { window.Close(); }

            StackPanel? FileRow(string name) => scroll.GetVisualDescendants().OfType<StackPanel>()
                .SingleOrDefault(row => row.Name == "DiffChangeFileRow" &&
                    row.DataContext is DiffFileGroupViewModel file && file.RelativePath == name && row.IsEffectivelyVisible);
            static Grid[] Body(StackPanel file) => file.GetVisualDescendants().OfType<Grid>()
                .Where(row => row.Name == "DiffChangeLineRow" && row.DataContext is DiffLine).ToArray();
            ScrollContentPresenter? NativeViewport() => scroll.GetVisualDescendants()
                .OfType<ScrollContentPresenter>().FirstOrDefault(item => ReferenceEquals(item.TemplatedParent, scroll));
            bool Intersects(StackPanel row) => row.TranslatePoint(default, scroll) is { } top &&
                top.Y < scroll.Viewport.Height && top.Y + Math.Min(row.Bounds.Height, 24) > 0;
            bool IntersectsNative(StackPanel row) => NativeViewport() is { IsArrangeValid: true } viewport &&
                row.TranslatePoint(default, viewport) is { } top && top.Y < viewport.Bounds.Height &&
                top.Y + Math.Min(row.Bounds.Height, 24) > 0;
            static int PresentedCount(DiffFileGroupViewModel file) =>
                typeof(DiffFileGroupViewModel).GetProperty("PresentedRows")?.GetValue(file) is System.Collections.IEnumerable rows
                    ? rows.Cast<object>().Count() : 0;
            string Git(params string[] arguments)
            {
                var info = new ProcessStartInfo("git")
                {
                    WorkingDirectory = fixture.FullName, RedirectStandardOutput = true,
                    RedirectStandardError = true, UseShellExecute = false
                };
                info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                info.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
                foreach (var argument in arguments) info.ArgumentList.Add(argument);
                using var process = Process.Start(info)!;
                var output = process.StandardOutput.ReadToEnd();
                var error = process.StandardError.ReadToEnd();
                Require(process.WaitForExit(3000) && process.ExitCode == 0, "isolated Git fixture command failed: " + error);
                return output.TrimEnd('\r','\n');
            }
        }
        finally
        {
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            fixture.Delete(recursive: true);
        }
    }
}
