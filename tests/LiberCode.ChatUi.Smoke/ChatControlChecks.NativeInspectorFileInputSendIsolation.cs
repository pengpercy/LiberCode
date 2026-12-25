using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorFileInputSendIsolation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
            "isolated Linux native inspector input fixture");
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("local").FullName;
        var markdown = Path.Combine(checkout, "notes.md");
        var code = Path.Combine(checkout, "peer.ts");
        const string source = "**cu**e\n\ncue\n\ncue\n";
        const string codeText = "const cue = 1;\nconst other = cue;\n";
        const string mainDraft = "Original unsent main conversation draft.";
        File.WriteAllText(markdown, source);
        File.WriteAllText(code, codeText);
        var database = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:inspector-send-isolation", checkout);
        var thread = store.CreateThread("inspector-send-isolation", "Fixture", "Inspector input isolation", Selection);
        store.WriteComposerDraft(thread.ThreadId, mainDraft);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        Require(vm.Providers.Count == 0, "no configured provider can execute");
        var attempts = new List<(string? Owner, string Text, string? Action)>();
        var capture = new AsyncRelayCommand<string?>(action =>
        {
            // The actual generated command route is intercepted before any
            // controls bind. It has no provider, persistence or dispatch.
            attempts.Add((vm.ActiveThread?.ThreadId, vm.ComposerText, action));
            return Task.CompletedTask;
        });
        var original = vm.SendPromptCommand;
        typeof(MainWindowViewModel).GetFields(hidden).Single(field => ReferenceEquals(field.GetValue(vm), original))
            .SetValue(vm, capture);
        Require(ReferenceEquals(vm.SendPromptCommand, capture), "the actual main send command is inert before mounting");
        var chat = vm.Settings.VisibleGroups.SelectMany(group => group.Pages).Single(page => page.Name == "Chat");
        chat.Cards.SelectMany(card => card.Rows).Single(row => row.Name == "发送消息").Value = "⌘Enter";
        var window = new MainWindow { Width = 1320, Height = 800, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            var panel = window.FindControl<RightPanelTabs>("Inspector")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var main = composer.FindControl<TextBox>("MessageInput")!;
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            var editor = panel.FindControl<TextBox>("InspectorTextEditor")!;
            var editorFind = panel.FindControl<TextBox>("InspectorEditorFind")!;
            var toggle = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
            var markdownHost = panel.FindControl<Border>("InspectorMarkdownHost")!;
            var renderedFind = panel.FindControl<TextBox>("InspectorMarkdownFind")!;
            var renderedCount = panel.FindControl<TextBlock>("InspectorMarkdownFindCount")!;
            var sourceFind = panel.FindControl<TextBox>("InspectorSourceFind")!;
            var sourceCount = panel.FindControl<TextBlock>("InspectorSourceFindCount")!;
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            var oldRoutes = new List<string>();
            WaitFor(() => main.IsEffectivelyVisible && main.Text == mainDraft && vm.ComposerText == mainDraft &&
                ReferenceEquals(send.Command, capture) && window.IsActive,
                "actual main composer has the exact persisted separate draft and binds the inert send command");
            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("notes.md", markdown, null, "", ""));
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == markdown && vm.IsFileViewerVisible &&
                vm.CanStartInspectorTextEdit && vm.InspectorFileText.Contains("**cu**e", StringComparison.Ordinal),
                "actual authorized local Markdown file mounts");
            Click(window, panel.FindControl<Button>("EditInspectorText")!);
            WaitFor(() => editor.IsEffectivelyVisible && editor.Text == source && vm.IsInspectorTextEditing,
                "actual clean editable source mounts its own native text input");
            ClickOwned(editor);
            WaitFor(() => Focused(editor), "physical local source click focuses its real editor");
            Require(Unchanged() && vm.InspectorTextDraft == source && attempts.Count == 0,
                "exact editor preflight owns source, distinct persisted main draft and zero main capture");
            Console.WriteLine("native inspector input send isolation preflight: real mounted clean local editor focused, original independent main draft and inert send command");
            Attempt("editor", editor, source);
            Require(vm.InspectorTextDraft == source, "Mod+Enter cannot alter the clean local editor draft");

            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control, "f");
            WaitFor(() => Focused(editorFind) && editorFind.IsEffectivelyVisible, "physical Mod+F opens current local editor Find");
            window.KeyTextInput("cue");
            WaitFor(() => editorFind.Text == "cue" && Focused(editorFind), "physical query typing owns exact editor Find");
            Attempt("editor Find", editorFind, "cue");
            Require(vm.InspectorTextDraft == source && editor.Text == source, "editor query chord leaves the actual source draft untouched");
            Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None, "\r");
            WaitFor(() => Focused(editor) && editor.SelectedText == "cue", "ordinary editor Find Enter still selects actual source match");

            Click(window, toggle);
            FindTextBlock[] RenderRows() => markdownHost.GetVisualDescendants().OfType<FindTextBlock>().ToArray();
            WaitFor(() => markdownHost.IsEffectivelyVisible && !editor.IsEffectivelyVisible && RenderRows().Length == 3,
                "real rendered Markdown preview is visible with three paragraphs");
            ClickOwned(RenderRows()[0]);
            WaitFor(() => RenderRows()[0].IsFocused, "physical rendered paragraph owns native focus");
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control, "f");
            WaitFor(() => Focused(renderedFind) && renderedFind.IsEffectivelyVisible, "physical Mod+F opens current rendered Markdown Find");
            window.KeyTextInput("cue");
            WaitFor(() => renderedFind.Text == "cue" && Focused(renderedFind) && renderedCount.Text == "1/3",
                "actual rendered query matches all three paragraphs");
            Attempt("rendered Find", renderedFind, "cue");
            Require(renderedCount.Text == "1/3" && markdownHost.IsEffectivelyVisible,
                "Mod+Enter neither navigates nor closes rendered Find");
            Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None, "\r");
            WaitFor(() => renderedCount.Text == "2/3", "ordinary rendered Find Enter still advances");
            Press(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None, "\u001b");
            WaitFor(() => !renderedFind.IsEffectivelyVisible, "ordinary Escape closes only local rendered Find");
            Click(window, toggle);
            WaitFor(() => editor.IsEffectivelyVisible && editor.Text == source && vm.InspectorTextDraft == source,
                "actual editor returns clean after local rendered search");
            Click(window, panel.FindControl<Button>("CancelInspectorTextEdit")!);
            WaitFor(() => !vm.IsInspectorTextEditing && File.ReadAllText(markdown) == source,
                "leave the ordinary unchanged edit visit");

            vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("peer.ts", code, null, "", ""));
            FindTextBlock[] CodeRows() => lines.GetVisualDescendants().OfType<FindTextBlock>()
                .Where(row => row.IsEffectivelyVisible && row.DataContext is InspectorFileLine { Number: > 0 }).ToArray();
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == code && vm.IsFileViewerVisible &&
                CodeRows().FirstOrDefault()?.Text == "const cue = 1;", "actual independent local read-only source mounts");
            ClickOwned(CodeRows()[0]);
            WaitFor(() => CodeRows()[0].IsFocused, "physical source row owns native focus");
            Press(Key.F, PhysicalKey.F, RawInputModifiers.Control, "f");
            WaitFor(() => Focused(sourceFind) && sourceFind.IsEffectivelyVisible, "physical Mod+F opens current source Find");
            window.KeyTextInput("cue");
            WaitFor(() => sourceFind.Text == "cue" && Focused(sourceFind) && sourceCount.Text == "1/2",
                "actual source Find query has two exact matches");
            Attempt("source Find", sourceFind, "cue");
            Require(sourceCount.Text == "1/2", "Mod+Enter does not step or close source Find");
            Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.None, "\r");
            WaitFor(() => sourceCount.Text == "2/2", "ordinary source Find Enter still advances");
            Press(Key.Escape, PhysicalKey.Escape, RawInputModifiers.None, "\u001b");
            WaitFor(() => !sourceFind.IsEffectivelyVisible, "ordinary Escape closes only local source Find");

            // Ensure main still has its own exact real key route, even while
            // the ordinary inspector is open; this command is inert too.
            var beforeMain = attempts.Count;
            ClickOwned(main);
            WaitFor(() => Focused(main) && main.Text == mainDraft, "physical focus returns to actual main composer");
            Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
            Require(attempts.Count == beforeMain + 1 && attempts[^1] == (thread.ThreadId, mainDraft, null) && Unchanged(),
                "actual main composer Mod+Enter still routes exactly once to its own inert capture");
            if (oldRoutes.SequenceEqual(["editor", "editor Find", "rendered Find", "source Find"]) &&
                attempts.Count == 5)
                throw new InvalidOperationException("native inspector input send isolation red: four physically focused local inputs wrongly invoke exact main draft send command");
            Require(oldRoutes.Count == 0 && attempts.Count == 1 && Unchanged(),
                "only exact main composer, never four independent local inspector inputs, routes to main send");
            Console.WriteLine("native inspector input send isolation accepted: physical editor and three Find inputs block unrelated main draft command, ordinary local keys and exact main composer route preserved");

            bool Focused(TextBox field) => field.IsFocused && field.IsEffectivelyVisible && field.IsEffectivelyEnabled &&
                ReferenceEquals(window.FocusManager?.GetFocusedElement(), field);
            bool Unchanged() => vm.ActiveThread?.ThreadId == thread.ThreadId &&
                vm.ComposerText == mainDraft && main.Text == mainDraft &&
                observer.ReadComposerDraft(thread.ThreadId) == mainDraft &&
                observer.GetThread(thread.ThreadId) is { Turns.Count: 0 } && observer.ReadComposerQueue().Count == 0 &&
                File.ReadAllText(markdown) == source && File.ReadAllText(code) == codeText && !vm.IsThreadFindOpen;
            void Attempt(string label, TextBox field, string literal)
            {
                Require(Focused(field) && field.Text == literal && Unchanged(),
                    "actual exact current " + label + " owns focus before unrelated Mod+Enter");
                var before = attempts.Count;
                Press(Key.Enter, PhysicalKey.Enter, RawInputModifiers.Control);
                if (attempts.Count == before + 1 && attempts[^1] == (thread.ThreadId, mainDraft, null))
                    oldRoutes.Add(label);
                else Require(attempts.Count == before, "no duplicate, foreign or alternate command from " + label);
                Require(Focused(field) && field.Text == literal && Unchanged(),
                    "actual " + label + " value, focus and persisted state remain untouched");
            }
            void ClickOwned(Control control)
            {
                Point? HitPoint()
                {
                    if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || !control.IsArrangeValid) return null;
                    if (control is FindTextBlock text)
                    {
                        foreach (var rect in text.TextLayout.HitTestTextRange(0, 1))
                        {
                            var glyph = new Point(text.Padding.Left + rect.Center.X, text.Padding.Top + rect.Center.Y);
                            if (rect.Width > 0 && rect.Height > 0 && Owned(glyph, out var point)) return point;
                        }
                        return null;
                    }
                    return Owned(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), out var center) ? center : null;
                }
                bool Owned(Point local, out Point at)
                {
                    at = default;
                    if (control.TranslatePoint(local, window) is not { } point ||
                        window.InputHitTest(point) is not Visual hit ||
                        !(ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit))) return false;
                    at = point;
                    return true;
                }
                WaitFor(() => HitPoint().HasValue, "actual mounted input or glyph owns its physical pointer");
                var point = HitPoint()!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Pump(70);
            }
            void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers, string? symbol = null)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol);
                Pump(70);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
