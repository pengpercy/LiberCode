using System.Reflection;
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
    internal static void NativeComposerStashKeyboard(bool verifyDeleteChord = false)
    {
        var folder = Directory.CreateTempSubdirectory("libercode-native-stash-keys-");
        try
        {
            var path = Path.Combine(folder.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            store.WriteSetting("project.location:stash-key-fixture", folder.FullName);
            var owner = store.CreateThread("stash-key-fixture", "Fixture", "Stash owner", Selection);
            var other = store.CreateThread("stash-key-fixture", "Fixture", "Unrelated stash", Selection);
            Put(owner.ThreadId, "second prompt");
            Put(owner.ThreadId, "first prompt");
            Put(other.ThreadId, "unrelated prompt");
            if (verifyDeleteChord) store.WriteComposerDraft(owner.ThreadId, "Keep authored draft");
            Require(store.ListThreadComposerStash(owner.ThreadId).Select(row => row.Preview).SequenceEqual(["first prompt", "second prompt"]),
                "the disposable repository has exactly two independent durable entries in the native order");
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(owner.ThreadId) };
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 930, Height = 680, Content = composer };
            try
            {
                window.Show(); Pump(160);
                var badge = composer.FindControl<Button>("ComposerStashBadge");
                Require(badge is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Flyout: Flyout },
                    "the real Composer has a keyboard-accessible current-thread stash badge");
                var flyout = (Flyout)badge!.Flyout!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                OpenFromBadge();
                Await(() => Visible("stashRestore").Length == 2 && Visible("stashRestore")[0].IsFocused,
                    "opening by Enter focuses the first actual native restore row");
                if (verifyDeleteChord)
                {
                    foreach (var ignored in new[] { RawInputModifiers.Control | RawInputModifiers.Shift,
                                                  RawInputModifiers.Meta | RawInputModifiers.Alt })
                    {
                        Press(PopupHost(), Key.Back, PhysicalKey.Backspace, ignored);
                        Require(flyout.IsOpen && Visible("stashRestore").Length == 2 &&
                            store.ListThreadComposerStash(owner.ThreadId).Select(row => row.Preview).SequenceEqual(["first prompt", "second prompt"]) &&
                            input.Text == "Keep authored draft", "Shift/Alt chords preserve both actual SQLite entries and authored draft");
                    }

                    var host = PopupHost();
                    host.KeyPress(Key.Back, RawInputModifiers.Control, PhysicalKey.Backspace, null);
                    host.KeyPress(Key.Back, RawInputModifiers.Control, PhysicalKey.Backspace, null);
                    host.KeyRelease(Key.Back, RawInputModifiers.Control, PhysicalKey.Backspace, null);
                    Await(() => flyout.IsOpen && Visible("stashRestore") is [var remaining] && remaining.IsFocused &&
                        store.ListThreadComposerStash(owner.ThreadId).Count == 1,
                        "plain Ctrl+Backspace removes exactly the highlight, including a repeated keydown");
                    Require(store.ListThreadComposerStash(owner.ThreadId).Single().Preview == "second prompt" && input.Text == "Keep authored draft",
                        "first exact deletion keeps the second entry and current draft");

                    Press(PopupHost(), Key.Back, PhysicalKey.Backspace, RawInputModifiers.Meta);
                    Await(() => !flyout.IsOpen && store.ListThreadComposerStash(owner.ThreadId).Count == 0,
                        "plain Meta+Backspace removes the final highlighted entry and closes the real popup");
                    using var chordStore = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                    Require(input.Text == "Keep authored draft" && chordStore.ReadFullComposerDraftState(owner.ThreadId)?.Body == "Keep authored draft" &&
                        chordStore.ListThreadComposerStash(other.ThreadId).Single().Preview == "unrelated prompt" &&
                        chordStore.GetThread(owner.ThreadId)!.Turns.Count == 0 && chordStore.ReadComposerQueue().Count == 0,
                        "chord deletion never rewrites draft, touches a foreign owner or sends work");
                    return;
                }
                Press(PopupHost(), Key.Down, PhysicalKey.ArrowDown);
                Require(Visible("stashRestore")[1].IsFocused, "Down moves focus to the second stash, not the editor");
                Press(PopupHost(), Key.Enter, PhysicalKey.Enter);
                Await(() => !flyout.IsOpen && input.Text == "second prompt",
                    "Enter restores exactly the highlighted second prompt and closes the native stash popup");
                Require(store.ListThreadComposerStash(owner.ThreadId).Single().Preview == "first prompt", "only the second entry was consumed");
                OpenFromBadge();
                var delete = Visible("stashDelete").Single();
                Require(delete.Focus(), "the last actual Delete button gets real keyboard focus");
                Press(PopupHost(), Key.Enter, PhysicalKey.Enter);
                Await(() => !flyout.IsOpen && store.ListThreadComposerStash(owner.ThreadId).Count == 0,
                    "focused Delete Enter deletes only the remaining stash and closes the popup");
                using var fresh = SqliteOrchestrationEngine.OpenCurrentSchema(path);
                Require(input.Text == "second prompt" && fresh.ReadFullComposerDraftState(owner.ThreadId)?.Body == "second prompt" &&
                    fresh.ListThreadComposerStash(other.ThreadId).Single().Preview == "unrelated prompt" &&
                    fresh.GetThread(owner.ThreadId)!.Turns.Count == 0 && fresh.ReadComposerQueue().Count == 0,
                    "Delete never overwrites the restored draft, deletes another owner's stash or queues a turn");

                void OpenFromBadge()
                {
                    Require(badge!.Focus(), "keyboard can focus the actual Composer stash badge");
                    Press(window, Key.Enter, PhysicalKey.Enter);
                    Await(() => flyout.IsOpen, "Enter on the badge opens its native popup");
                }
                Button[] Visible(string @class) => ((Control)flyout.Content!).GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.Classes.Contains(@class)).ToArray();
                TopLevel PopupHost() => TopLevel.GetTopLevel((Control)flyout.Content!) ?? window;
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
            }
            void Put(string id, string prompt)
            {
                store.WriteComposerDraft(id, prompt);
                Require(store.TryStashComposerDraft(id, prompt), "a real SQLite draft was stashed");
            }
        }
        finally { folder.Delete(recursive: true); }

        static void Press(TopLevel host, Key key, PhysicalKey code, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            host.KeyPress(key, modifiers, code, null);
            host.KeyRelease(key, modifiers, code, null);
            Pump(125);
        }

        static void Await(Func<bool> predicate, string message)
        {
            for (var i = 0; i < 240 && !predicate(); i++) Pump(20);
            Require(predicate(), message);
        }
    }
}
