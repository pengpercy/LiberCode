using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen RightPanelTabs.test.tsx:28–48. Exercise the actual Add menu and guide;
    // the static fixture has no live preview browser, providers or background workers.
    internal static void NativeInspectorSurfaceKeys()
    {
        const string draft = "Keep this draft";
        var engine = new InMemoryOrchestrationEngine();
        var owner = engine.CreateThread("surface", "Fixture", "Surface keys", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = owner };
        var window = new MainWindow { Width = 1280, Height = 790, DataContext = workspace };
        var launches = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, launches.Add);
        var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        window.Show();
        try
        {
            workspace.IsRightPanelOpen = true;
            workspace.ActiveRightPanelTab = "";
            workspace.ComposerText = draft;
            Pump(260);
            var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            var add = window.FindControl<Button>("AddPanelButton")!;
            var flyout = (Flyout)add.Flyout!;
            var menu = (StackPanel)flyout.Content!;
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var preview = panel.FindControl<ScrollViewer>("InspectorPreviewSurface")!;
            var browser = menu.Children.OfType<Button>().Single(b => b.Tag is "Preview");
            var diff = menu.Children.OfType<Button>().Single(b => b.Tag is "Diff");
            var address = workspace.DisplayedPreviewAddress;
            var selections = 0;
            workspace.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainWindowViewModel.ActiveRightPanelTab) && workspace.IsPreviewTab)
                    selections++;
            };

            var popup = OpenMenu();
            Require(browser.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "B") &&
                browser.IsEffectivelyVisible && browser.IsEffectivelyEnabled, "the browser row advertises B");
            diff.IsEnabled = false;
            Press(popup, Key.None, PhysicalKey.D, "\u0432");
            Require(flyout.IsOpen && menu.IsKeyboardFocusWithin && !diff.IsEffectivelyEnabled &&
                workspace.IsInspectorGuide && !workspace.IsDiffTab, "physical D cannot choose an unavailable Diff action");
            diff.IsEnabled = true;

            foreach (var symbol in new[] { "\u0438", "\u03b2", "\u0e34", "\u0644\u0627", "b" })
            {
                var before = selections;
                Press(popup, symbol == "b" ? Key.B : Key.None, PhysicalKey.B, symbol);
                Require(!flyout.IsOpen && selections == before + 1 && workspace.IsPreviewTab && preview.IsEffectivelyVisible,
                    "physical B selects the advertised native browser once and dismisses Add");
                Require(workspace.ComposerText == draft && workspace.DisplayedPreviewAddress == address &&
                    workspace.InspectorTabs.Count(tab => tab.Id == "Preview") == 1,
                    "selecting the preview neither navigates nor changes the unsent draft or duplicates tabs");
                workspace.ActiveRightPanelTab = "";
                Pump(100);
                popup = OpenMenu();
            }

            Press(popup, Key.ImeProcessed, PhysicalKey.B, "\u0438");
            Press(popup, Key.DeadCharProcessed, PhysicalKey.B, "\u03b2");
            Press(popup, Key.None, PhysicalKey.B, "\u0438", RawInputModifiers.Control | RawInputModifiers.Alt);
            Press(popup, Key.None, PhysicalKey.B, "\u0438", RawInputModifiers.Alt);
            Press(popup, Key.None, PhysicalKey.B, "\u0438", RawInputModifiers.Meta);
            Press(popup, Key.None, PhysicalKey.B, "\u0438", RawInputModifiers.Control);
            Press(popup, Key.None, PhysicalKey.B, "!");
            Press(popup, Key.None, PhysicalKey.B, "é");
            Press(popup, Key.None, PhysicalKey.B, "e\u0301");
            Press(popup, Key.None, PhysicalKey.B, "βx");
            Press(popup, Key.None, PhysicalKey.B, "🙂");
            Press(popup, Key.None, PhysicalKey.None, "\u0438");
            Require(flyout.IsOpen && menu.IsKeyboardFocusWithin && workspace.IsInspectorGuide &&
                selections == 5 && workspace.ComposerText == draft,
                "IME, layout text, punctuation, mixed scripts, modifiers and missing physical keys do not choose B");
            Press(popup, Key.F, PhysicalKey.B, "f");
            Require(!flyout.IsOpen && workspace.IsFilesTab && selections == 5,
                "the typed Latin shortcut wins over another physical key");

            workspace.ActiveRightPanelTab = "";
            Pump(130);
            var guide = panel.GetVisualDescendants().OfType<Button>()
                .Single(b => b.CommandParameter is "Preview" && b.IsEffectivelyVisible);
            Require(guide.Focus() && guide.IsFocused, "the visible launcher row owns guide focus");
            Press(window, Key.None, PhysicalKey.B, "\u0644\u0627");
            Require(workspace.IsPreviewTab && preview.IsEffectivelyVisible && selections == 6 &&
                workspace.ComposerText == draft && workspace.DisplayedPreviewAddress == address &&
                launches.Count == 0 && engine.ListThreads().Single().Turns.Count == 0,
                "the focused guide uses the same multi-code-point physical shortcut without navigating");

            TopLevel OpenMenu()
            {
                Require(!flyout.IsOpen && editor.Focus() && editor.IsFocused && workspace.IsInspectorGuide,
                    "the composer holds focus before opening Add");
                Press(window, Key.T, PhysicalKey.T, "t", primary);
                Pump(140);
                Require(flyout.IsOpen && menu.IsKeyboardFocusWithin, "Mod+T opens and focuses the native menu");
                return TopLevel.GetTopLevel(menu)!;
            }
        }
        finally { window.Close(); }

        static void Press(TopLevel root, Key key, PhysicalKey physical, string symbol, RawInputModifiers mods = RawInputModifiers.None)
        {
            root.KeyPress(key, mods, physical, symbol);
            root.KeyRelease(key, mods, physical, symbol);
            Pump(100);
        }
    }
}
