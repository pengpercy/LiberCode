using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInlineRecommendedPrompt()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "inline-recommended-prompt-fixture";
        const string existing = "A real draft with a middle caret";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.FullName;
        var database = Path.Combine(root, "fixture.sqlite");
        using var store = new SqliteOrchestrationEngine(database);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        store.WriteSetting("project.location:" + project, root);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        var tabOwner = store.CreateThread(project, "Fixture", "Physical Tab owner", Selection);
        var rightOwner = store.CreateThread(project, "Fixture", "Physical Right owner", Selection);
        var noOffer = store.CreateThread(project, "Fixture", "Ordinary editor owner", Selection);
        store.WriteComposerDraft(noOffer.ThreadId, existing);
        var vm = new MainWindowViewModel(store);
        if (!vm.Projects.Any(item => item.Id == project))
            vm.Projects.Add(new ProjectOption(project, "Offline recommendation fixture", "Local", root));
        vm.ActiveThread = tabOwner;
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var recommendationOwner = typeof(MainWindowViewModel).GetProperty("RecommendedPromptTargetId", hidden)!;
        var composer = new Composer { DataContext = vm };
        var continued = new Button { Content = "Next keyboard focus target", IsTabStop = true };
        var host = new StackPanel { Children = { composer, continued } };
        var window = new Window { Width = 890, Height = 570, Content = host, DataContext = vm };
        try
        {
            window.Show(); window.Activate();
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var overlay = composer.FindControl<TextBlock>("InlineRecommendedPrompt");
            WaitFor(() => window.IsActive && editor.IsEffectivelyVisible && editor.IsEffectivelyEnabled &&
                editor.Bounds.Width > 0 && vm.ActiveThread?.ThreadId == tabOwner.ThreadId &&
                typeof(MainWindowViewModel).GetProperty("CurrentProject", hidden)!.GetValue(vm) is ProjectOption { IsRemote: false, IsArchived: false } owner && owner.Id == project,
                "the real owned empty local editor is mounted in an active window");
            Require((editor.Focus() || editor.IsFocused) && editor.IsFocused && string.IsNullOrEmpty(editor.Text) && editor.CaretIndex == 0 &&
                recommendationOwner.GetValue(vm) is string eligible && eligible == tabOwner.ThreadId &&
                reader.ReadComposerDraft(tabOwner.ThreadId) is null or "" && NoDispatch(),
                "the persisted local owner is eligible and the physical key will come from its real empty editor");
            Console.WriteLine("Native inline recommendation preflight: real focused empty owned local composer, no turn or queue.");

            var suggested = ArmOffer(tabOwner.ThreadId);
            KeyTap(Key.Tab, PhysicalKey.Tab);
            Require(suggested is not null && editor.Text == suggested && vm.ComposerText == suggested,
                "W1205 red: plain Tab must accept the visible inline recommended prompt into the owned empty draft");
            Require(EditorAccepted(suggested!, tabOwner.ThreadId) && reader.ReadComposerDraft(rightOwner.ThreadId) is null or "" &&
                reader.ReadComposerDraft(noOffer.ThreadId) == existing,
                "Tab fills only its durable exact draft, retains editor focus/caret, and never creates a turn or queue entry");

            vm.ActiveThread = rightOwner;
            WaitFor(() => string.IsNullOrEmpty(editor.Text) &&
                recommendationOwner.GetValue(vm) is string next && next == rightOwner.ThreadId,
                "the independent Right-arrow owner has a freshly empty real editor");
            Require((editor.Focus() || editor.IsFocused) && editor.IsFocused, "the real empty Right-arrow editor has focus");
            Require(ArmOffer(rightOwner.ThreadId) == suggested,
                "a second physical menu choice independently arms the same exact localized recommendation");
            KeyTap(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Shift);
            Require(string.IsNullOrEmpty(editor.Text) && VisibleOffer() == suggested &&
                reader.ReadComposerDraft(rightOwner.ThreadId) is null or "",
                "Shift+Right remains native editing and never fills the visible recommendation");
            KeyTap(Key.Right, PhysicalKey.ArrowRight);
            Require(EditorAccepted(suggested!, rightOwner.ThreadId) &&
                reader.ReadComposerDraft(tabOwner.ThreadId) == suggested && reader.ReadComposerDraft(noOffer.ThreadId) == existing,
                "plain Right fills the second exact durable draft only and retains editor focus/caret");

            vm.ActiveThread = noOffer;
            WaitFor(() => editor.Text == existing && vm.ComposerText == existing, "the third owner restores its distinct unsent text");
            Require((editor.Focus() || editor.IsFocused) && editor.IsFocused && VisibleOffer() is null,
                "ordinary editing with a draft never shows the prompt offer");
            editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex = 2;
            KeyTap(Key.Right, PhysicalKey.ArrowRight);
            Require(editor.IsFocused && editor.CaretIndex == 3 && editor.Text == existing,
                "plain Right advances the native caret instead of intercepting when there is no visible suggestion");
            KeyTap(Key.Tab, PhysicalKey.Tab);
            Require(!editor.IsFocused && editor.Text == existing && vm.ComposerText == existing &&
                reader.ReadComposerDraft(noOffer.ThreadId) == existing &&
                reader.ReadComposerDraft(tabOwner.ThreadId) == suggested &&
                reader.ReadComposerDraft(rightOwner.ThreadId) == suggested && NoDispatch(),
                "plain Tab without an offer performs ordinary focus traversal without modifying any actual draft");
            Console.WriteLine("Native inline recommendation accepted: physical opt-in then visible local prompt filled independently by physical Tab and Right; ordinary focus/caret and exact drafts preserved.");

            string ArmOffer(string ownerId)
            {
                Require(VisibleOffer() is null && string.IsNullOrEmpty(editor.Text) && editor.IsFocused,
                    "no inline prompt is offered spontaneously before the physical opt-in");
                var point = Center(editor, window);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                ContextMenu? menu = null;
                WaitFor(() => (menu = editor.ContextMenu) is { IsOpen: true },
                    "physical right click opens the real mounted editor ContextMenu");
                var recommendations = menu!.Items.OfType<MenuItem>()
                    .Single(item => item.Name == "RecommendedComposerPrompts");
                Require(recommendations.IsEffectivelyEnabled && recommendations.Focus(),
                    "the real local recommendation submenu is enabled and focuses");
                var menuHost = TopLevel.GetTopLevel(recommendations)!;
                menuHost.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                menuHost.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                WaitFor(() => recommendations.IsSubMenuOpen,
                    "the physical Right key opens that actual nested recommendation submenu");
                var optIn = recommendations.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "ArmInlineRecommendedPrompt");
                Console.WriteLine("Native inline recommendation menu preflight: physical right click and real recommendation submenu open.");
                Require(optIn is not null,
                    "W1205 red: the real Recommended Prompts submenu must expose deliberate inline suggestion opt-in");
                WaitFor(() => optIn is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Bounds.Width: > 0 } &&
                    TopLevel.GetTopLevel(optIn) is { } popup && optIn.TranslatePoint(new Avalonia.Point(
                        optIn.Bounds.Width / 2, optIn.Bounds.Height / 2), popup) is { } hitPoint &&
                        popup.InputHitTest(hitPoint) is Avalonia.Visual hit && (ReferenceEquals(hit, optIn) ||
                            optIn.IsVisualAncestorOf(hit)), "the actual submenu leaf is laid out and takes physical pointer input");
                var leaf = optIn!;
                var host = TopLevel.GetTopLevel(leaf)!;
                var target = leaf.TranslatePoint(new Avalonia.Point(leaf.Bounds.Width / 2, leaf.Bounds.Height / 2), host)!.Value;
                host.MouseMove(target);
                host.MouseDown(target, MouseButton.Left);
                host.MouseUp(target, MouseButton.Left);
                WaitFor(() => !menu!.IsOpen && editor.IsFocused && VisibleOffer() is not null,
                    "clicking only the exact submenu leaf closes it and visibly arms the inline prompt on the real focused editor");
                Require(string.IsNullOrEmpty(editor.Text) && string.IsNullOrEmpty(vm.ComposerText) &&
                    reader.ReadComposerDraft(ownerId) is null or "" && NoDispatch(),
                    "physical opt-in arms an offer but does not write, fill or send a draft");
                return VisibleOffer()!;
            }

            string? VisibleOffer() => overlay is { IsEffectivelyVisible: true, Bounds.Width: > 0,
                Text: "Run the checks" or "运行检查" } ? overlay.Text : null;
            bool EditorAccepted(string expected, string ownerId) =>
                VisibleOffer() is null && editor.IsFocused && editor.Text == expected && vm.ComposerText == expected &&
                editor.CaretIndex == expected.Length && editor.SelectionStart == expected.Length &&
                editor.SelectionEnd == expected.Length && reader.ReadComposerDraft(ownerId) == expected && NoDispatch();
            bool NoDispatch() => reader.ReadComposerQueue().Count == 0 && vm.Attachments.Count == 0 &&
                vm.ReplyDraft is null && reader.GetThread(tabOwner.ThreadId)!.Turns.Count == 0 &&
                reader.GetThread(rightOwner.ThreadId)!.Turns.Count == 0 && reader.GetThread(noOffer.ThreadId)!.Turns.Count == 0;
            void KeyTap(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, physical, null);
                window.KeyRelease(key, modifiers, physical, null);
                Pump(100);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }
}
