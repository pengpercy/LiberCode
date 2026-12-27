using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerDeepOrderedNewline()
    {
        // An ordinary numbered item nested below an exact numbered parent
        // can begin beyond the four-column code threshold. The editor must
        // recognize an explicit contiguous parent chain, not indentation alone.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string original = "1. parent\n   1. child\n      1. granfoobar\n      2. following\n   2. sibling\n2. outside";
        const string expected = "1. parent\n   1. child\n      1. gran\n      2. foobar\n      3. following\n   2. sibling\n2. outside";
        const string initial = "1. foobar";
        var folder = Directory.CreateTempSubdirectory("lc-native-deep-ordered-enter-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var path = Path.Combine(folder.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:deep-list-fixture", folder.FullName);
            store.WriteSetting("client.composer.sendShortcut", "mod-enter");
            var owner = store.CreateThread("deep-list-fixture", "Fixture", "Deep ordered list", Selection);
            var peer = store.CreateThread("deep-list-fixture", "Fixture", "Independent", Selection);
            store.WriteComposerDraft(owner.ThreadId, initial);
            store.WriteComposerDraft(peer.ThreadId, "independent draft");
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var composer = new Composer { DataContext = vm };
            var host = window = new Window { Width = 930, Height = 620, Content = composer };
            host.Show(); host.Activate(); Pump(150);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            Require(editor.IsEffectivelyVisible && editor.Focus() && editor.Text == initial && vm.ComposerText == initial,
                "actual editor owns the exact persisted plain numbered draft");
            Enter(5);
            Require(Edited("1. fo\n2. obar", 9) && Durable(),
                "existing literal top-level split still preserves the suffix and never sends");
            Undo(initial);
            Replace(original);
            var caret = original.IndexOf("foobar", StringComparison.Ordinal);
            var expectedCaret = expected.IndexOf("foobar", StringComparison.Ordinal);
            Require(caret > 0 && expectedCaret > caret && editor.Text == original && Durable(),
                "actual editor holds exact three-level ordered list and independent draft before deep split");
            Console.WriteLine("Native deep ordered newline preflight: mounted persisted composer, existing top-level split and Undo, literal three-level draft, independent unsent state.");
            Enter(caret);
            var literal = original.Insert(caret, "\n");
            if (Edited(literal, caret + 1))
                Console.WriteLine("Native deep ordered newline old outcome: actual deep item inserted only a literal newline, no next marker or sibling renumber.");
            Require(Edited(expected, expectedCaret) && Durable(),
                "native deep ordered newline red: an owned nested numbered item must continue at its exact parent content column and renumber only equal-depth siblings");
            Undo(original);
            Require(Durable(), "one physical Undo restores whole nested split and renumber and independent state");

            // A four-column child under a two-digit parent is valid, but the
            // identical indentation by itself may instead be Markdown code.
            const string wide = "10. parent\n    1) child\n    2) next\n11. outer";
            Replace(wide);
            Enter(wide.IndexOf("\n    2)", StringComparison.Ordinal));
            const string wideExpected = "10. parent\n    1) child\n    2) \n    3) next\n11. outer";
            Require(Edited(wideExpected, wideExpected.IndexOf("\n    3)", StringComparison.Ordinal)) && Durable(),
                "a two-digit parent's exact four-column child with right-parenthesis delimiter continues locally");
            Undo(wide);
            const string later = "1. parent\n   1. child\n      1. first\n      2. laterfoobar\n      3. stay";
            const string laterExpected = "1. parent\n   1. child\n      1. first\n      2. later\n      3. foobar\n      4. stay";
            Replace(later);
            Enter(later.IndexOf("foobar", StringComparison.Ordinal));
            Require(Edited(laterExpected, laterExpected.IndexOf("foobar", StringComparison.Ordinal)) && Durable(),
                "a later deep sibling continues only with an exact earlier ordinary list start");
            Undo(later);
            foreach (var unprovenStart in new[]
            {
                "1. parent\n   2. child\n      1. grand",
                "1. parent\n   1. child\n      2. grand",
                "1. parent\n   1. child\n      01. grand",
            })
            {
                Replace(unprovenStart);
                Enter(unprovenStart.Length);
                Require(Edited(unprovenStart + "\n", unprovenStart.Length + 1) && Durable(),
                    "nonliteral-one first sibling at either nested level cannot prove an interrupting list");
                Undo(unprovenStart);
            }
            Console.WriteLine("Native deep ordered newline list-start proof: physical later sibling continues, non-one and padded-one nested starts remain literal.");
            // Even a valid nested chain needs an independently proven root.
            // Blank-separated ordinary prose is safe; an interrupting
            // non-one marker or possible raw HTML block is not.
            const string separated = "Introduction\n\n10. parent\n    1. child\n       1. grandfoobar";
            const string separatedExpected = "Introduction\n\n10. parent\n    1. child\n       1. grand\n       2. foobar";
            Replace(separated);
            Enter(separated.IndexOf("foobar", StringComparison.Ordinal));
            Require(Edited(separatedExpected, separatedExpected.IndexOf("foobar", StringComparison.Ordinal)) && Durable(),
                "ordinary prose separated by a blank proves a fresh numbered root and continues the exact deep item");
            Undo(separated);
            foreach (var unprovenRoot in new[]
            {
                "paragraph\n2. parent\n   1. child\n      1. grand",
                "paragraph\n   2. parent\n      1. grand",
                "<!--\n\n1. parent\n   1. child\n      1. grand",
                "<script>\n\n1. parent\n   1. child\n      1. grand",
            })
            {
                Replace(unprovenRoot);
                Enter(unprovenRoot.Length);
                Require(Edited(unprovenRoot + "\n", unprovenRoot.Length + 1) && Durable(),
                    "adjacent nonblank prose or earlier raw HTML cannot prove the ordinary nested root; exact literal newline only");
                Undo(unprovenRoot);
            }
            Console.WriteLine("Native deep ordered newline root proof: blank-separated ordinary prose continues, interrupting numbered roots and earlier raw HTML stay literal.");
            const string descendant = "1. parent\n   1. child\n      1. grand\n         1. deeper\n      2. stay";
            Replace(descendant);
            var descendantAt = descendant.IndexOf("\n         1.", StringComparison.Ordinal);
            Enter(descendantAt);
            Require(Edited(descendant.Insert(descendantAt, "\n"), descendantAt + 1) && Durable(),
                "an unadmitted further descendant prevents the entire structured split; existing later bytes stay untouched");
            Undo(descendant);
            foreach (var ambiguousTail in new[]
            {
                "1. parent\n   1. child\n      1. grand\n      prose\n      2. stay",
                "1. parent\n   1. child\n      1. grand\n      2) mixed\n      3. stay",
            })
            {
                Replace(ambiguousTail);
                var splitAt = ambiguousTail.IndexOf("\n      ", ambiguousTail.IndexOf("grand", StringComparison.Ordinal), StringComparison.Ordinal);
                Enter(splitAt);
                Require(Edited(ambiguousTail.Insert(splitAt, "\n"), splitAt + 1) && Durable(),
                    "ambiguous same-depth prose or mixed delimiter refuses the whole structured split and preserves later same-depth numbered bytes");
                Undo(ambiguousTail);
            }
            Console.WriteLine("Native deep ordered newline ambiguous tail: physical Enter remains literal for same-depth prose and mixed delimiters; later numbered bytes and one Undo preserved.");
            // CommonMark blank lines contain only ASCII space and tab;
            // an NBSP paragraph cannot establish a root or terminate an
            // adjacent same-depth sibling proof.
            const string nbspRoot = "\u00a0\n2. parent\n   1. child\n      1. grand";
            Replace(nbspRoot);
            Enter(nbspRoot.Length);
            Require(Edited(nbspRoot + "\n", nbspRoot.Length + 1) && Durable(),
                "NBSP predecessor is nonblank Markdown and cannot prove an interrupting numbered root");
            Undo(nbspRoot);
            const string nbspTail = "1. parent\n   1. child\n      1. grand\n      \u00a0\n      2. stay";
            Replace(nbspTail);
            var nbspAt = nbspTail.IndexOf("\n      \u00a0", StringComparison.Ordinal);
            Enter(nbspAt);
            Require(Edited(nbspTail.Insert(nbspAt, "\n"), nbspAt + 1) && Durable(),
                "NBSP same-depth tail cannot terminate sibling proof or leave later numbering half-renumbered");
            Undo(nbspTail);
            Console.WriteLine("Native deep ordered newline ASCII blank proof: physical NBSP root and tail are nonblank, exact literal newline and later numbered bytes preserved.");
            foreach (var unsupported in new[] { "    1. code", "1. parent\n\n    1. code", "1. parent\n      1. code",
                "1. parent\n\t1. code", "1. parent\n   1. child\n      prose\n      1. code" })
            {
                Replace(unsupported);
                Enter(unsupported.Length);
                Require(Edited(unsupported + "\n", unsupported.Length + 1) && Durable(),
                    "unowned, blank-separated, wrong-column, tab or interrupted deep prose remains literal, not an inferred numbered child");
            }
            const string fenced = "1. parent\n   ```md\n      1. code";
            Replace(fenced);
            Enter(fenced.Length);
            Require(Edited(fenced + "\n      ", fenced.Length + 7) && Durable(),
                "existing fenced code indentation keeps priority over list continuation");
            const string bullet = "1. parent\n   - bullet";
            Replace(bullet);
            Enter(bullet.Length);
            Require(Edited(bullet + "\n   - ", bullet.Length + 6) && Durable(),
                "existing nonempty bullet continuation is unchanged");
            Replace(original);
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = caret;
            host.KeyPress(Key.ImeProcessed, RawInputModifiers.None, PhysicalKey.Enter, null);
            host.KeyRelease(Key.ImeProcessed, RawInputModifiers.None, PhysicalKey.Enter, null); Pump(90);
            Require(Edited(original, caret) && Durable(), "IME-processed physical Enter cannot trigger nested list continuation");
            Enter(caret);
            Require(Edited(expected, expectedCaret), "fresh ordinary Enter still uses the exact nested list route");
            vm.SelectThreadCommand.Execute(peer);
            Wait(() => vm.ActiveThread?.ThreadId == peer.ThreadId && vm.ComposerText == "independent draft",
                "existing thread switch flushes source draft and restores independent editor");
            Require(reader.ReadComposerDraft(owner.ThreadId) == expected && reader.ReadComposerDraft(peer.ThreadId) == "independent draft" &&
                reader.GetThread(owner.ThreadId)!.Turns.Count == 0 && reader.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                reader.ReadComposerQueue().Count == 0, "independent SQLite sees exact edited draft and no queued/sent turn");
            Console.WriteLine("Native deep ordered newline accepted: exact nested split and bounded sibling renumber, one Undo, code/IME/bullet controls, independent saved draft and no send.");

            bool Durable() => vm.ActiveThread?.ThreadId == owner.ThreadId &&
                reader.ReadComposerDraft(peer.ThreadId) == "independent draft" && reader.ReadComposerQueue().Count == 0 &&
                reader.GetThread(owner.ThreadId)!.Turns.Count == 0 && reader.GetThread(peer.ThreadId)!.Turns.Count == 0;
            bool Edited(string text, int expectedPosition) => editor.Text == text && vm.ComposerText == text &&
                editor.IsFocused && editor.CaretIndex == expectedPosition && editor.SelectionStart == editor.SelectionEnd;
            void Replace(string text)
            {
                Require(editor.IsFocused || editor.Focus(), "actual composer editor owns input");
                editor.SelectAll(); host.KeyTextInput(text); Pump(90);
                Require(editor.Text == text && vm.ComposerText == text, "physical multiline text replaces the exact owned draft");
            }
            void Enter(int position)
            {
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = position;
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Pump(90);
            }
            void Undo(string text)
            {
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                host.KeyPress(Key.Z, mod, PhysicalKey.Z, "z"); host.KeyRelease(Key.Z, mod, PhysicalKey.Z, "z"); Pump(100);
                Require(editor.Text == text && vm.ComposerText == text && editor.IsFocused,
                    "one physical Undo restores original full text in exact owned editor and model");
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            folder.Delete(recursive: true);
        }
        static void Wait(Func<bool> ready, string message)
        {
            for (var i = 0; i < 180 && !ready(); i++) Pump(25);
            Require(ready(), message);
        }
    }
}
