using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task NativeTypographyHeadingMetrics()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-heading-metrics";
        const string draft = "Separate draft unchanged.";
        const string codeSource = "literal_value";
        const string prose = "Ordinary body stays ordinary.";
        string[] titles = ["HeadingAlpha", "HeadingBeta", "HeadingGamma", "HeadingDelta", "HeadingEpsilon", "HeadingZeta"];
        var reply = string.Join("\n\n", titles.Select((title, index) => new string('#', index + 1) + " " + title)) +
            "\n\n" + prose + "\n\n```text\n" + codeSource + "\n```";
        var directory = Directory.CreateTempSubdirectory("libercode-heading-metrics-");
        try
        {
            var database = Path.Combine(directory.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSettings([("project.location:" + project, directory.FullName),
                ("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
            var thread = store.CreateThread(project, "Typography", "Heading metrics", Selection);
            var turn = store.AppendTurn(thread.ThreadId, "Show levels", reply, Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId),
                IsRightPanelOpen = false, IsTerminalOpen = false, IsSidebarOpen = false };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var main = new MainWindow { Width = 1200, Height = 960, DataContext = vm };
            var settings = new SettingsWindow { Width = 930, Height = 810, DataContext = vm.Settings };
            main.Show(); main.Activate();
            try
            {
                var timeline = main.FindControl<MessagesTimeline>("Timeline")!;
                var input = main.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                var find = timeline.FindControl<TextBox>("ThreadFindField")!;
                var clipboard = main.Clipboard ?? throw new InvalidOperationException("Missing isolated clipboard.");
                MarkdownBody? Body() => timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(
                    x => x.Name == "SettledAssistantMessage" && x.IsEffectivelyVisible && x.SourceText == reply &&
                        x.Turn?.Record.TurnId == turn.TurnId);
                static string Literal(FindTextBlock block) => block.Text ?? block.Inlines?.Text ?? "";
                FindTextBlock? Block(string literal) => Body()?.GetVisualDescendants().OfType<FindTextBlock>()
                    .SingleOrDefault(x => x.IsEffectivelyVisible && Literal(x) == literal);
                WaitFor(() => Body() is not null && titles.All(title => Block(title) is { Bounds.Width: > 0 }) &&
                    Block(prose) is { Bounds.Width: > 0 } && Block(codeSource) is { Bounds.Width: > 0 },
                    "actual persisted complete assistant body, six headings, prose and fenced code mounted");
                var body = Body()!;
                var headings = titles.Select(title => Block(title)!).ToArray();
                var ordinary = Block(prose)!;
                var code = Block(codeSource)!;
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                var findSpans = typeof(FindTextBlock).GetMethod("FindSpans", hidden)!;
                double[] legacy = [18, 15, 15, 15, 15, 15];
                double[] baseline = [21, 19, 17, 15, 15, 15];
                double[] grown = [26, 24, 21, 19, 19, 19];
                (double Width, double Height)[] Glyphs() => headings.Select(x =>
                {
                    var rect = x.TextLayout.HitTestTextRange(0, Literal(x).Length).Single(r => r.Width > 0 && r.Height > 0);
                    return (rect.Width, rect.Height);
                }).ToArray();
                bool SameOwners() => ReferenceEquals(Body(), body) && titles.Select(title => Block(title)).SequenceEqual(headings) &&
                    ReferenceEquals(Block(prose), ordinary) && ReferenceEquals(Block(codeSource), code) &&
                    headings.All(x => x.IsAttachedToVisualTree()) && body.SourceText == reply;
                bool Original() => SameOwners() && observer.GetThread(thread.ThreadId)?.Turns.Single().AssistantMarkdown == reply &&
                    observer.ReadComposerDraft(thread.ThreadId) == draft && input.Text == draft && observer.ReadComposerQueue().Count == 0;
                bool Sizes(double[] expected, double bodySize, double codeSize) => SameOwners() &&
                    headings.Select(x => x.FontSize).SequenceEqual(expected) && ordinary.FontSize == bodySize && code.FontSize == codeSize;
                void RequireSizes(double[] expected, double bodySize, double codeSize) =>
                    WaitFor(() => Sizes(expected, bodySize, codeSize), "exact same mounted heading/prose/code font sizes " +
                        string.Join(",", expected) + " / " + bodySize + "/" + codeSize);
                bool SameFind() => vm.IsThreadFindOpen && find.Text == titles[0] && vm.ThreadFindQuery == titles[0] &&
                    vm.ThreadFindCount == "1/1" && !vm.IsThreadFindPending &&
                    vm.ActiveThreadFindHit is { IsUser: false, TurnId: var id } && id == turn.TurnId &&
                    headings[0].FindQuery == titles[0] && ((ValueTuple<int, int>[])findSpans.Invoke(headings[0], null)!)
                        .SequenceEqual(new[] { (0, titles[0].Length) });

                RequireSizes(legacy, 14, 12);
                var legacyGlyphs = Glyphs();
                Require(input.Focus(), "actual main composer receives physical Find shortcut");
                main.KeyPress(Key.F, primary, PhysicalKey.F, "f");
                main.KeyRelease(Key.F, primary, PhysicalKey.F, "f");
                WaitFor(() => find.IsFocused && find.IsEffectivelyVisible && vm.IsThreadFindOpen, "physical primary F opens the native Find field");
                main.KeyTextInput(titles[0]);
                WaitFor(SameFind, "actual unique heading is found and highlighted against its original source owner");
                await CopyHeading();
                Require(Original() && SameFind() && observer.ReadSetting("appearance.type-enabled") is null,
                    "legacy heading real geometry, exact Find/clipboard and independent draft precede any settings change");
                settings.Show(); settings.Activate();
                vm.Settings.SelectPage(vm.Settings.VisibleGroups.SelectMany(group => group.Pages).Single(page => page.Name == "Appearance"));
                WaitFor(() => settings.GetVisualDescendants().OfType<CheckBox>().Any(x =>
                    x.IsEffectivelyVisible && x.Name == "TypographyEnableOption"), "actual Appearance typography opt-in mounted");
                var enable = settings.GetVisualDescendants().OfType<CheckBox>().Single(x =>
                    x.IsEffectivelyVisible && x.Name == "TypographyEnableOption");
                FocusSetting(enable);
                var priorSelection = (headings[0].SelectionStart, headings[0].SelectionEnd);
                Toggle();
                WaitFor(() => vm.Settings.TypographyEnabled && vm.Settings.Typography.BaseFontSize == 16 &&
                    ordinary.FontSize == 16 && code.FontSize == 12 && observer.ReadSetting("appearance.type-enabled") == "1",
                    "actual persisted opt-in updates ordinary prose and retains independent native code metric");
                Pump(100);
                Require(Original() && SameFind() && (headings[0].SelectionStart, headings[0].SelectionEnd) == priorSelection,
                    "opt-in preserves exact original mounted controls/selection bounds, active Find and durable message");
                Console.WriteLine("native heading typography preflight: actual legacy six levels and physical copy/Find, persisted base16 opt-in has ordinary16/code12");
                if (headings.Select(x => x.FontSize).SequenceEqual(legacy) && Glyphs().SequenceEqual(legacyGlyphs))
                    throw new InvalidOperationException("native heading typography old outcome: all six mounted heading fonts and measured glyphs stay at legacy sizes after actual base16 opt-in");
                RequireSizes(baseline, 16, 12);
                var baselineGlyphs = Glyphs();
                Require(baselineGlyphs[0].Width > legacyGlyphs[0].Width && baselineGlyphs[1].Width > legacyGlyphs[1].Width &&
                    baselineGlyphs[2].Width > legacyGlyphs[2].Width && baselineGlyphs.Skip(3).SequenceEqual(legacyGlyphs.Skip(3)),
                    "actual measured native glyph widths follow the three changed levels, while unchanged levels remain exact");
                var basis = settings.GetVisualDescendants().OfType<NumericUpDown>().Single(x => x.IsEffectivelyVisible && x.Name == "TypographyBaseInput");
                var editor = basis.GetVisualDescendants().OfType<TextBox>().Single(x => x.IsEffectivelyVisible);
                FocusSetting(editor);
                var beforeGrow = (headings[0].SelectionStart, headings[0].SelectionEnd);
                editor.SelectAll(); settings.KeyTextInput("20");
                settings.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                settings.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                RequireSizes(grown, 20, 15);
                WaitFor(() => observer.ReadSetting("appearance.type-base") == "20", "exact committed native base size reaches independent reader");
                Require(Glyphs().Zip(baselineGlyphs).All(pair => pair.First.Width > pair.Second.Width) &&
                    (headings[0].SelectionStart, headings[0].SelectionEnd) == beforeGrow && SameFind() && Original(),
                    "all six measured glyphs grow in place with selection, original Find and data intact");
                main.Activate();
                await CopyHeading();
                FocusSetting(enable);
                var beforeOff = (headings[0].SelectionStart, headings[0].SelectionEnd);
                Toggle();
                RequireSizes(legacy, 14, 12);
                Require(observer.ReadSetting("appearance.type-enabled") == "0" && observer.ReadSetting("appearance.type-base") == "20" &&
                    Glyphs().SequenceEqual(legacyGlyphs) && (headings[0].SelectionStart, headings[0].SelectionEnd) == beforeOff &&
                    Original() && SameFind(), "physical disable restores measured legacy density on same controls without rewriting preferences or selection");
                main.Activate();
                await CopyHeading();
                Require(Original() && SameFind(), "final actual copy and Find retain exact original transcript and draft");
                Console.WriteLine("native heading typography accepted: six exact live heading metrics and glyph geometry, same mounted owners, legacy restore and raw Find/copy/draft preserved");

                void FocusSetting(Control control)
                {
                    settings.Activate(); control.BringIntoView();
                    WaitFor(() => control.IsAttachedToVisualTree() && control.IsEffectivelyVisible &&
                        control.IsEffectivelyEnabled && control.Bounds.Width > 0 && control.Bounds.Height > 0,
                        "actual Appearance control measured and enabled: " + control.Name);
                    Require(control.Focus(NavigationMethod.Tab) && control.IsFocused, "actual Appearance field owns native input");
                }
                void Toggle()
                {
                    Require(enable.IsFocused, "native opt-in owns physical Space");
                    settings.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                    settings.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                }
                async Task CopyHeading()
                {
                    main.Activate();
                    headings[0].BringIntoView();
                    Pump(120);
                    Point At(int offset)
                    {
                        var rect = headings[0].TextLayout.HitTestTextPosition(offset);
                        return headings[0].TranslatePoint(new Point(headings[0].Padding.Left + rect.Left + (offset == 0 ? .75 : -.25),
                            headings[0].Padding.Top + rect.Center.Y), main) ?? throw new InvalidOperationException("heading detached");
                    }
                    var start = At(0); var end = At(titles[0].Length);
                    await clipboard.SetTextAsync("heading sentinel");
                    main.MouseMove(start); main.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
                    main.MouseMove(end, RawInputModifiers.LeftMouseButton); main.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
                    WaitFor(() => headings[0].IsFocused && headings[0].SelectedText == titles[0], "actual native heading full literal selection");
                    main.KeyPress(Key.C, primary, PhysicalKey.C, null); main.KeyRelease(Key.C, primary, PhysicalKey.C, null);
                    Pump(120);
                    Require(await clipboard.TryGetTextAsync() == titles[0], "ordinary physical native Copy retains exact heading literal");
                }
            }
            finally
            {
                settings.Close(); main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
