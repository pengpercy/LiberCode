using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTypography()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var dir = Directory.CreateTempSubdirectory("libercode-typography-");
        try
        {
            var path = Path.Combine(dir.FullName, "fixture.db");
            using var db = new SqliteOrchestrationEngine(path);
            db.WriteSetting("providers.enableUpdateChecks", "false");
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var thread = db.CreateThread("typography", "Typography", "Typography", Selection);
            var source = new string('x', 400);
            var reply = "Typography fixture paragraph.\n\n```text\n" + source + "\n```";
            db.AppendTurn(thread.ThreadId, "Render a real assistant reply", reply, Selection);
            db.WriteSetting("project.location:typography", dir.FullName);
            // Run the writable workspace because static preview intentionally
            // suppresses every persisted setting and draft mutation.
            var workspace = new MainWindowViewModel(db);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            workspace.ActiveThread = db.GetThread(thread.ThreadId);
            var main = new MainWindow { DataContext = workspace, Height = 800, Width = 1150 };
            var settings = new SettingsWindow { DataContext = workspace.Settings, Height = 800, Width = 920 };
            main.Show();
            settings.Show();
            try
            {
                // Start on the existing Appearance page so this witness isolates
                // the actual typography controls, not settings-sidebar navigation.
                workspace.Settings.SelectPage(workspace.Settings.VisibleGroups.SelectMany(group => group.Pages)
                    .Single(page => page.Name == "Appearance"));
                WaitFor(() => settings.GetVisualDescendants().OfType<TextBox>().Any(x =>
                    x.IsEffectivelyVisible && x.Name == "InterfaceFontInput"), "real Appearance settings mounted");
                var enable = settings.GetVisualDescendants().OfType<CheckBox>().SingleOrDefault(x =>
                    x.IsEffectivelyVisible && x.Name == "TypographyEnableOption")
                    ?? throw new InvalidOperationException("Appearance is mounted but lacks native typography opt-in");
                var shellFontSize = main.FontSize;
                workspace.DockTerminalCommand.Execute(null);
                var canvas = main.FindControl<TerminalDrawer>("Terminal")!
                    .FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                WaitFor(() => canvas.IsEffectivelyVisible && canvas.Bounds.Width > 0 && canvas.Session is not null,
                    "native terminal drawer has an arranged local session");
                var session = canvas.Session!;
                MarkdownBody? Reply() => main.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(body =>
                    body.Classes.Contains("chatMessageBody") && body.IsEffectivelyVisible &&
                    body.Name != "StreamingAssistantMessage" && body.SourceText == reply);
                WaitFor(() => Reply()?.GetVisualDescendants().OfType<Border>()
                    .Any(x => x.Classes.Contains("markdownCodeBlock")) == true,
                    "settled persisted assistant reply is rendered in the native transcript");
                var markdown = Reply()!;
                var prose = markdown.GetVisualDescendants().OfType<FindTextBlock>()
                    .Single(block => block.Classes.Contains("markdownProse"));
                var frame = markdown.GetVisualDescendants().OfType<Border>().Single(x => x.Classes.Contains("markdownCodeBlock"));
                var wrap = frame.GetVisualDescendants().OfType<ToggleButton>().Single(x => x.Classes.Contains("markdownCodeWrap"));
                var scroll = frame.GetVisualDescendants().OfType<ScrollViewer>().Single();
                var code = frame.GetVisualDescendants().OfType<FindTextBlock>().Single();
                var codeFamily = code.FontFamily;
                var terminalFamily = typeof(TerminalCanvas).GetField("MonoFont", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null);
                void AssertSizes(double expectedBase, double expectedCode, double expectedTerminal) =>
                    WaitFor(() => markdown.FontSize == expectedBase && prose.FontSize == expectedBase &&
                        code.FontSize == expectedCode &&
                        TerminalSize() == expectedTerminal && main.FontSize == shellFontSize,
                        $"native assistant/code/terminal sizes {expectedBase}/{expectedCode}/{expectedTerminal} with shell unchanged " +
                        $"(observed {markdown.FontSize}/{code.FontSize}/{TerminalSize()}, shell {main.FontSize})");
                double? TerminalSize() => typeof(TerminalCanvas).GetProperty("TerminalFontSize")?.GetValue(canvas) as double?;
                (double Width, double Height) Metric() =>
                    ((double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!,
                     (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!);
                (int Columns, int Rows) AssertGrid()
                {
                    var metric = Metric();
                    var width = canvas.Bounds.Width - 28;
                    var height = canvas.Bounds.Height - 20;
                    var snapshot = session.ScreenBuffer.GetSnapshot(0);
                    Require(ReferenceEquals(canvas.Session, session) && width >= 40 && height >= 20 &&
                        snapshot.Columns == Math.Clamp((int)(width / metric.Width), 20, 240) &&
                        snapshot.Rows == Math.Clamp((int)(height / metric.Height), 5, 120),
                        "terminal retains its native session and real screen grid follows measured cells");
                    return (snapshot.Columns, snapshot.Rows);
                }
                AssertSizes(14, 12, 13);
                var legacyMetric = Metric();
                var legacyGrid = AssertGrid();
                Require(enable.IsChecked == false && Read("enabled") is null &&
                    legacyMetric.Width > 0 && legacyMetric.Height > 0 &&
                    wrap.IsChecked == false && code.TextLayout.TextLines.Count == 1 && scroll.Extent.Width > scroll.Viewport.Width &&
                    Read("code") is null && Read("terminal") is null,
                    "fresh install keeps the legacy prose, code, terminal and native nowrap before opt-in");
                ClickSettings(enable);
                AssertSizes(16, 12, 10.5);
                Require(enable.IsChecked == true && Read("enabled") == "1", "native checkbox persists the opt-in");
                var basis = Input("TypographyBaseInput");
                var codeInput = Input("TypographyCodeInput");
                var terminalInput = Input("TypographyTerminalInput");
                var wrapInput = settings.GetVisualDescendants().OfType<CheckBox>().Single(x =>
                    x.IsEffectivelyVisible && x.Name == "TypographyWrapOption");
                var smallMetric = Metric();
                var smallGrid = AssertGrid();
                Set(basis, "20");
                AssertSizes(20, 15, 13);
                Require(Metric().Width > smallMetric.Width && Metric().Height > smallMetric.Height,
                    "raised base increases both measured native terminal cell dimensions");
                var scaledGrid = AssertGrid();
                Require(scaledGrid.Columns < smallGrid.Columns || scaledGrid.Rows < smallGrid.Rows,
                    "more space per cell changes the current terminal screen geometry");
                ClickSettings(wrapInput);
                WaitFor(() => wrap.IsChecked == true && code.TextWrapping == TextWrapping.Wrap &&
                    scroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled && code.TextLayout.TextLines.Count > 1,
                    "native setting lays out the mounted long fence across multiple rendered lines");
                Set(codeInput, "11");
                Set(terminalInput, "11.5");
                AssertSizes(20, 11, 11.5);
                Require(Read("base") == "20" && Read("code") == "11" && Read("terminal") == "11.5" && Read("wrap") == "1",
                    "independent SQLite reader sees all four committed settings");
                ClickSettings(Reset("TypographyResetCode"));
                AssertSizes(20, 15, 11.5);
                Require(string.IsNullOrEmpty(Read("code")) && Read("terminal") == "11.5",
                    "code reset clears only code override");
                Set(codeInput, "11");
                ClickSettings(Reset("TypographyResetTerminal"));
                AssertSizes(20, 11, 13);
                Require(Read("code") == "11" && string.IsNullOrEmpty(Read("terminal")),
                    "terminal reset clears only terminal override");
                var metricsBeforeFamily = Metric();
                var gridBeforeFamily = AssertGrid();
                var face = FontManager.Current.SystemFonts.Select(x => x.Name)
                    .Where(x => !string.Equals(x, main.FontFamily.Name, StringComparison.OrdinalIgnoreCase) &&
                        x.Length is > 0 and <= 128 && x.Trim() == x && !x.Any(char.IsControl) &&
                        x.IndexOfAny([':', '#', ',', '/', '\\']) < 0)
                    .OrderBy(x => x switch { "DejaVu Serif" => 0, "DejaVu Sans" => 1, _ => 2 }).First();
                var familyInput = settings.GetVisualDescendants().OfType<TextBox>().Single(x =>
                    x.IsEffectivelyVisible && x.Name == "InterfaceFontInput");
                // Follow the independent interface-family witness's real text
                // and commit sequence; wait for the edit to hit its binding.
                FocusSettings(familyInput);
                Pump(60);
                familyInput.SelectAll();
                settings.KeyTextInput(face);
                WaitFor(() => familyInput.IsFocused && familyInput.Text == face &&
                    workspace.Settings.InterfaceFontDraft == face, "native interface-family editor receives exact draft");
                settings.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                settings.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                WaitFor(() => main.FontFamily.Name == face && observer.ReadSetting("appearance.interface-font") == face,
                    "native settings changes and persists installed interface family");
                AssertSizes(20, 11, 13);
                Require(Equals(codeFamily, code.FontFamily) && Equals(terminalFamily,
                    typeof(TerminalCanvas).GetField("MonoFont", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)) &&
                    Metric() == metricsBeforeFamily && AssertGrid() == gridBeforeFamily &&
                    wrap.IsChecked == true && code.TextLayout.TextLines.Count > 1 && code.Text == source,
                    "family and resets preserve mono faces, terminal grid, wrap, and exact code");

                ClickSettings(enable);
                AssertSizes(14, 12, 13);
                WaitFor(() => wrap.IsChecked == false && code.TextLayout.TextLines.Count == 1 &&
                    scroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Auto,
                    "disabling returns the already mounted assistant code to legacy nowrap");
                Require(enable.IsChecked == false && Read("enabled") == "0" && Read("base") == "20" &&
                    Read("code") == "11" && Read("wrap") == "1" && Metric() == legacyMetric && AssertGrid() == legacyGrid,
                    "disabling restores the legacy terminal grid and retains custom preferences");
                ClickSettings(enable);
                AssertSizes(20, 11, 13);
                WaitFor(() => wrap.IsChecked == true && code.TextLayout.TextLines.Count > 1,
                    "re-enabling restores persisted wrap without a second edit");
                ClickSettings(enable);
                AssertSizes(14, 12, 13);

                using var restoredStore = new SqliteOrchestrationEngine(path);
                var reopened = new MainWindowViewModel(restoredStore);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(reopened.Settings, null);
                try
                {
                    // Runtime lookup allows the exact same test source to build against the old version.
                    var resolved = typeof(SettingsViewModel).GetProperty("Typography")?.GetValue(reopened.Settings);
                    object? ReadResolved(string name) => resolved?.GetType().GetProperty(name)?.GetValue(resolved);
                    Require(Equals(typeof(SettingsViewModel).GetProperty("TypographyEnabled")?.GetValue(reopened.Settings), false) &&
                        Equals(ReadResolved("BaseFontSize"), 20d) && Equals(ReadResolved("CodeFontSize"), 11d) &&
                        Equals(ReadResolved("TerminalFontSize"), 13d) && Equals(ReadResolved("CodeWordBreak"), true) &&
                        Equals(ReadResolved("IsCodeFontSizeCustom"), true) && Equals(ReadResolved("IsTerminalFontSizeCustom"), false),
                        "new settings workspace reads back the committed typography, including independent override state");
                }
                finally { typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(reopened, null); }
            }
            finally
            {
                settings.Close();
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }

            NumericUpDown Input(string name) => settings.GetVisualDescendants().OfType<NumericUpDown>()
                .SingleOrDefault(x => x.IsEffectivelyVisible && x.Name == name)
                ?? throw new InvalidOperationException("Appearance is mounted but lacks native typography control " + name);

            void FocusSettings(Control control)
            {
                settings.Activate();
                control.BringIntoView();
                WaitFor(() => control.IsAttachedToVisualTree() && control.IsEffectivelyVisible &&
                    control.IsEffectivelyEnabled && control.Bounds.Width > 0 && control.Bounds.Height > 0,
                    "native settings control is laid out and enabled: " + control.Name);
                Require(control.Focus(NavigationMethod.Tab) && control.IsFocused,
                    "native settings control can take keyboard focus: " + control.Name);
            }

            void ClickSettings(Control control)
            {
                FocusSettings(control);
                var host = TopLevel.GetTopLevel(control)!;
                host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                Pump(100);
            }

            void EnterText(TextBox editor, string value)
            {
                FocusSettings(editor);
                editor.SelectAll();
                settings.KeyTextInput(value);
                settings.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                settings.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump(120);
            }

            void Set(NumericUpDown input, string value) => EnterText(
                input.GetVisualDescendants().OfType<TextBox>().Single(x => x.IsEffectivelyVisible), value);

            Button Reset(string name) => settings.GetVisualDescendants().OfType<Button>().Single(x =>
                x.IsEffectivelyVisible && x.Name == name);

            string? Read(string field) => observer.ReadSetting("appearance.type-" + field);
        }
        finally { dir.Delete(recursive: true); }
    }
}
