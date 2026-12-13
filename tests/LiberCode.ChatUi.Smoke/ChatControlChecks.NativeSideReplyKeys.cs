using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSideReplyKeys()
    {
        // T3 useChatShortcuts.browser.test.tsx:289: a right-pane editor must not operate the main thread.
        var engine = new InMemoryOrchestrationEngine();
        var main = engine.CreateThread("fixture", "Fixture", "Main", Selection);
        var side = engine.CreateThread("fixture", "Fixture", "Side", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = main };
        var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        const string mainText = "ordinary private main draft";
        const string sideText = "separate side reply";
        var mainAttempts = new List<(string? Thread, string Text, string? Action)>();
        var sideAttempts = new List<(string? Thread, string Text)>();
        // Capture the real command routes before controls bind. Neither command can reach a provider.
        var captureMain = new AsyncRelayCommand<string?>(action =>
        {
            mainAttempts.Add((workspace.ActiveThread?.ThreadId, workspace.ComposerText, action));
            return Task.CompletedTask;
        });
        var captureSide = new RelayCommand(() => sideAttempts.Add((workspace.SideThread?.ThreadId, workspace.SideReply)));
        Intercept(workspace.SendPromptCommand, captureMain);
        Intercept(workspace.SendSideReplyCommand, captureSide);
        Require(ReferenceEquals(workspace.SendPromptCommand, captureMain) && ReferenceEquals(workspace.SendSideReplyCommand, captureSide),
            "the inert captures replace both generated commands before mounting");

        var window = new MainWindow { DataContext = workspace, Width = 1320, Height = 790 };
        window.Show();
        try
        {
            workspace.OpenRelatedThreadCommand.Execute(side);
            workspace.ComposerText = mainText;
            var chat = workspace.Settings.VisibleGroups.SelectMany(group => group.Pages).Single(page => page.Name == "Chat");
            chat.Cards.SelectMany(card => card.Rows).Single(row => row.Name == "发送消息").Value = "⌘Enter";
            Pump(230);
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            var pane = inspector.FindControl<Grid>("SideChat")!;
            var reply = pane.GetVisualDescendants().OfType<TextBox>().Single(input => input.IsEffectivelyVisible);
            var button = pane.GetVisualDescendants().OfType<Button>().Single(b => ReferenceEquals(b.Command, captureSide));
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Require(pane.IsEffectivelyVisible && workspace.IsSideThreadTab && reply.Focus() &&
                editor.IsEffectivelyVisible && editor.Text == mainText && button.IsEffectivelyEnabled &&
                ReferenceEquals(composer.FindControl<Button>("PrimarySendButton")!.Command, captureMain),
                "the actual window renders both composers and the two independent inert send commands");
            window.KeyTextInput(sideText);
            Pump(90);
            Require(reply.IsFocused && reply.Text == sideText && workspace.SideReply == sideText &&
                workspace.ComposerText == mainText && workspace.SideThread?.ThreadId == side.ThreadId &&
                workspace.ActiveThread?.ThreadId == main.ThreadId && mainAttempts.Count == 0 && sideAttempts.Count == 0,
                "a real side reply has focus with a different unsent ordinary main draft");
            Enter(primary);
            Require(mainAttempts.Count == 0,
                $"side reply Mod+Enter must not submit the main draft (captured main={mainAttempts.Count}, original={mainAttempts.SingleOrDefault() == (main.ThreadId, mainText, null)})");
            Require(sideAttempts.Count == 0 && reply.IsFocused && reply.Text == sideText && workspace.SideReply == sideText &&
                editor.Text == mainText && workspace.ComposerText == mainText,
                "the unsupported chord neither inserts a phantom newline nor sends either draft");

            var presenter = reply.GetVisualDescendants().OfType<TextPresenter>().Single();
            presenter.PreeditText = "正在输入";
            try { Enter(primary); }
            finally { presenter.PreeditText = ""; }
            Require(mainAttempts.Count == 0 && sideAttempts.Count == 0, "IME composition never reaches either send command");
            reply.SelectAll();
            window.KeyTextInput(sideText);
            Pump(65);
            reply.CaretIndex = reply.SelectionStart = reply.SelectionEnd = sideText.Length;
            Enter(RawInputModifiers.None);
            window.KeyTextInput("second line");
            Pump(65);
            Require(workspace.SideReply.Replace("\r\n", "\n", StringComparison.Ordinal) == sideText + "\nsecond line" &&
                mainAttempts.Count == 0 && sideAttempts.Count == 0, "ordinary side typing and newline still belong to the side editor");
            Click(window, button);
            Require(sideAttempts.Count == 1 && sideAttempts[0] == (side.ThreadId, workspace.SideReply) && mainAttempts.Count == 0,
                "only the existing side send button invokes the side command with its own draft");

            Require(editor.Focus() && editor.Text == mainText, "the main composer retains its separate ordinary draft");
            Enter(primary);
            Require(mainAttempts.Count == 1 && mainAttempts[0] == (main.ThreadId, mainText, null) &&
                sideAttempts.Count == 1 && workspace.SideReply == sideAttempts[0].Text &&
                engine.GetThread(main.ThreadId)!.Turns.Count == 0 && engine.GetThread(side.ThreadId)!.Turns.Count == 0,
                "the configured main shortcut still routes once to the main command and neither capture wrote a turn");

            Require(reply.Focus(), "the side input can regain focus");
            window.KeyPress(Key.T, primary, PhysicalKey.T, "t");
            window.KeyRelease(Key.T, primary, PhysicalKey.T, "t");
            Pump(180);
            var add = window.FindControl<Button>("AddPanelButton")!;
            Require(add.Flyout?.IsOpen == true && mainAttempts.Count == 1 && sideAttempts.Count == 1,
                "the right-panel Add shortcut remains available inside a side chat");
            add.Flyout!.Hide();
        }
        finally { window.Close(); }

        void Enter(RawInputModifiers modifiers)
        {
            window.KeyPress(Key.Enter, modifiers, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, modifiers, PhysicalKey.Enter, null);
            Pump(90);
        }

        void Intercept(object original, object replacement) =>
            typeof(MainWindowViewModel).GetFields(BindingFlags.NonPublic | BindingFlags.Instance)
                .Single(field => ReferenceEquals(field.GetValue(workspace), original)).SetValue(workspace, replacement);
    }
}
