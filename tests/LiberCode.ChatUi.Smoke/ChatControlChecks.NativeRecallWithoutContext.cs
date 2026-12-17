using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeRecallWithoutContext()
    {
        const string image = "![image](t3-context://v1/image/img-1)";
        const string sent = "Look at [Terminal](t3-context://v1/terminal/term-1) please\n    indented  code\n" + image;
        const string expected = "Look at please\n    indented  code";
        var directory = Directory.CreateTempSubdirectory("lc-recall-context-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(directory.FullName, "recall.sqlite"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var shell = store.CreateThread("local-history", "History", "Reference recall", Selection);
            store.AppendTurn(shell.ThreadId, sent, "", Selection);
            store.AppendTurn(shell.ThreadId, image, "", Selection);
            var workspace = new MainWindowViewModel(store) { ActiveThread = store.GetThread(shell.ThreadId) };
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var composer = new Composer { DataContext = workspace };
            var window = new Window { Content = composer, Width = 900, Height = 580 };
            window.Show();
            window.Activate();
            try
            {
                var input = composer.FindControl<TextBox>("MessageInput")!;
                WaitFor(() => input.IsEffectivelyVisible && input.IsEffectivelyEnabled && input.Bounds.Width > 0,
                    "the actual empty native composer is available");
                var point = Center(input, window);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                WaitFor(() => input.IsFocused && string.IsNullOrEmpty(input.Text),
                    "real physical focus is in the empty native editor");
                Require(workspace.ActiveThread?.ThreadId == shell.ThreadId && DurableBodiesAreOriginal(),
                    "the fixture owns both canonical references in actual stored history");
                Console.WriteLine("W1097 native preflight: a focused empty composer owns the two exact durable reference-history rows.");
                Press(Key.Up, PhysicalKey.ArrowUp);
                WaitFor(() => !string.IsNullOrEmpty(input.Text), "the actual Up navigation recalled history");
                Require(input.Text == expected,
                    "W1097 red: Up must skip the chip-only row and recall only the authored body and indentation.");
                Require(DurableBodiesAreOriginal() && workspace.ActiveThread?.ThreadId == shell.ThreadId &&
                    store.ReadComposerQueue().Count == 0 && !workspace.IsActiveThreadRunning,
                    "recalling stripped context never changes the saved history or sends a message");
                input.CaretIndex = input.Text!.Length;
                Press(Key.Down, PhysicalKey.ArrowDown);
                WaitFor(() => string.IsNullOrEmpty(input.Text), "Down leaves history and restores the empty composer");
                Require(DurableBodiesAreOriginal(), "the exact stored bytes survived leaving history");
                Console.WriteLine("W1097 native recall: exact authored text/indentation, skips chip-only rows, no history modification or send.");

                bool DurableBodiesAreOriginal() => store.GetThread(shell.ThreadId)?.Turns.Select(turn => turn.UserMessage)
                    .SequenceEqual([sent, image]) == true;

                void Press(Key key, PhysicalKey physical)
                {
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
