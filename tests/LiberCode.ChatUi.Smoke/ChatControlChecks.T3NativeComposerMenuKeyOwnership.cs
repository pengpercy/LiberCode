using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeComposerMenuKeyOwnership()
    {
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture", "Fixture", "Composer key ownership", Selection);
        var workspace = CreateT3UiWorkspace(engine, thread);
        var composer = new Composer { DataContext = workspace };
        var window = new Window { Width = 900, Height = 620, Content = composer };
        window.Show();
        try
        {
            Pump(100);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Require(editor.Focus(), "native composer focus");
            Pump(45);
            var presenter = editor.GetVisualDescendants().OfType<TextPresenter>().Single();
            var replace = typeof(MainWindowViewModel).GetMethod("ChangeSuggestions",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            var handle = typeof(Composer).GetMethod("HandleInputKey",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            // Seed an already open local menu. Running input discovery would
            // exercise provider/filesystem paths unrelated to key ownership.
            ComposerSuggestion[] items =
            [
                new("/sample-one", "", "/sample-one", "SearchIcon"),
                new("/sample-two", "", "/sample-two", "SearchIcon"),
            ];
            replace.Invoke(workspace, [items]);
            workspace.IsComposerMenuOpen = true;
            var originalDraft = editor.Text;

            Require(Offer(Key.Down) && Highlight() == "/sample-two",
                "unmodified Down is handled and moves the native suggestion highlight");
            Require(Offer(Key.Up) && Highlight() == "/sample-one",
                "unmodified Up is handled and restores the highlight");
            foreach (var modifier in new[] { KeyModifiers.Control, KeyModifiers.Alt, KeyModifiers.Meta, KeyModifiers.Shift })
            {
                Require(!Offer(Key.Down, modifier) && !Offer(Key.Up, modifier) && Highlight() == "/sample-one",
                    $"modified arrows ({modifier}) remain editor-owned");
            }

            presenter.PreeditText = "未上屏";
            try
            {
                Require(!Offer(Key.Down) && !Offer(Key.Up) && Highlight() == "/sample-one",
                    "native preedit takes precedence even over an open suggestion menu");
            }
            finally { presenter.PreeditText = string.Empty; }

            Require(editor.Text == originalDraft && workspace.IsComposerMenuOpen &&
                workspace.Attachments.Count == 0 && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "selection changes never replace or submit the draft");
            bool Offer(Key key, KeyModifiers modifiers = KeyModifiers.None)
            {
                var args = new KeyEventArgs { Key = key, KeyModifiers = modifiers };
                handle.Invoke(composer, [editor, args]);
                return args.Handled;
            }
            string Highlight() => workspace.ComposerSuggestions.Single(item => item.IsSelected).Label;
        }
        finally { window.Close(); }
        Console.WriteLine("T3 composer menu keys: native plain-arrow ownership, modified and preedit yield to editor.");
    }
}
