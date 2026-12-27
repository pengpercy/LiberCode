using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerOrderedProsePaste()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string original = "1. a";
        const string prose = "one\ntwo";
        const string expected = original + "\n\n" + prose;
        var folder = Directory.CreateTempSubdirectory("lc-native-ordered-prose-paste-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var path = Path.Combine(folder.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:ordered-prose", folder.FullName);
            var owner = store.CreateThread("ordered-prose", "Fixture", "Ordered paste", Selection);
            var peer = store.CreateThread("ordered-prose", "Fixture", "Independent", Selection);
            store.WriteComposerDraft(owner.ThreadId, "- a");
            store.WriteComposerDraft(peer.ThreadId, "independent draft");
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var composer = new Composer { DataContext = vm };
            var host = window = new Window { Width = 900, Height = 600, Content = composer };
            host.Show(); host.Activate(); Pump(150);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var clipboard = host.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            Require(editor.IsEffectivelyVisible && editor.Focus() && editor.Text == "- a" && Durable(),
                "real persisted composer with independent draft owns exact bullet preflight");
            editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex = 3;
            Paste(prose);
            Require(Edited("- a\n\n" + prose) && Durable(), "existing physical bullet multiline paste exits the list");
            Replace(original);
            Require(Edited(original) && Durable(), "actual mounted composer owns exact ordinary ordered draft");
            Console.WriteLine("Native ordered prose paste preflight: real owned composer, existing bullet paragraph paste and exact ordered draft with independent unsent state.");
            Paste(prose);
            if (Edited(original + prose) && Durable())
                Console.WriteLine("Native ordered prose paste old outcome: actual ordinary multiline clipboard is concatenated inside numbered item.");
            Require(Edited(expected) && Durable(),
                "native ordered prose paste red: ordinary multiline clipboard must start after the exact top-level numbered list");
            Undo(original);

            foreach (var item in new[] { "10) a", "4. previous\n5. a", "intro\n\n7. a" })
            {
                Replace(item); Paste(prose);
                Require(Edited(item + "\n\n" + prose) && Durable(),
                    "ordinary top-level ordered list with alternate delimiter, adjacent chain or explicit blank boundary exits cleanly");
                Undo(item);
            }
            foreach (var item in new[] { "plain", "paragraph\n2. a", "1. prior\n2) a", "1. [x] task", "1. ",
                "    1. code", "```txt\n1. code", "> 1. quoted", "1. a\n   1. nested", "1234567890. literal",
                "1. 2. nested", "1. a  ", "1. a\\", "<script>\n\n1. a", "<!--\n\n1. a" })
            {
                Replace(item); Paste(prose);
                Require(Edited(item + prose) && Durable(), "unowned, nonordinary, ambiguous or code item remains ordinary literal paste");
            }
            foreach (var structured in new[] { "1. b\n2. c", "one\n2) c", "0000000001. b\nplain" })
            {
                Replace(original); Paste(structured);
                Require(Edited(original + structured) && Durable(),
                    "candidate numbered clipboard markers are not classified as ordinary multiline prose");
                Undo(original);
            }
            Replace("- a"); Paste("1. b\n2. c");
            Require(Edited("- a\n\n1. b\n2. c") && Durable(),
                "existing bullet behavior with numbered clipboard text remains untouched");
            Console.WriteLine("Native ordered prose paste structural boundaries: physical numbered clipboard, nested marker body, hard break and possible earlier raw HTML remain literal; old bullet route preserved.");
            Replace(original); Paste("one");
            Require(Edited(original + "one"), "one-line clipboard preserves existing literal route");
            Replace(original); Paste("\n\n" + prose);
            Require(Edited(expected), "explicit paragraph separation is never doubled");
            Replace(original); Paste(prose, asText: true);
            Require(Edited(original + prose) && Durable(), "explicit plain-text shortcut remains byte-literal");
            Replace(original);
            editor.CaretIndex = 4; editor.SelectionStart = 3; editor.SelectionEnd = 4;
            Require(editor.SelectionStart == 3 && editor.SelectionEnd == 4, "actual range selection precedes literal paste");
            Paste(prose);
            Require(editor.Text == "1. " + prose && vm.ComposerText == editor.Text && Durable(),
                "nonempty selection replacement remains literal, without inferred paragraph boundary");
            Replace(original); Paste(prose, rich: true);
            Require(Edited(original + prose) && Durable(), "independent HTML clipboard flavor retains existing literal route");
            Console.WriteLine("Native ordered prose paste controls: exact delimiter and top-level chain, one Undo, plain shortcut, selected range, task/code/ambiguous and rich clipboard remain literal.");
            Replace(original); Paste(prose);
            Require(Edited(expected) && Durable(), "fresh exact owner receives ordinary structured paste");
            vm.SelectThreadCommand.Execute(peer);
            Wait(() => vm.ActiveThread?.ThreadId == peer.ThreadId && vm.ComposerText == "independent draft",
                "existing thread switch flushes exact edited draft");
            Require(reader.ReadComposerDraft(owner.ThreadId) == expected && reader.ReadComposerDraft(peer.ThreadId) == "independent draft" &&
                reader.GetThread(owner.ThreadId)!.Turns.Count == 0 && reader.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                reader.ReadComposerQueue().Count == 0, "independent SQLite sees exact final draft and no turn or queue");
            Console.WriteLine("Native ordered prose paste accepted: physical top-level ordered list paragraph exit, exact clipboard and Undo, unchanged plain routes and durable isolated draft.");

            bool Durable() => vm.ActiveThread?.ThreadId == owner.ThreadId && vm.Attachments.Count == 0 &&
                reader.ReadComposerDraft(peer.ThreadId) == "independent draft" && reader.ReadComposerQueue().Count == 0 &&
                reader.GetThread(owner.ThreadId)!.Turns.Count == 0 && reader.GetThread(peer.ThreadId)!.Turns.Count == 0;
            bool Edited(string value) => editor.Text == value && vm.ComposerText == value && editor.IsFocused &&
                editor.CaretIndex == value.Length && editor.SelectionStart == editor.SelectionEnd;
            void Replace(string text)
            {
                Require(editor.IsFocused || editor.Focus(), "actual composer owns input");
                editor.SelectAll(); host.KeyTextInput(text); Pump(90);
                Require(Edited(text), "physical multiline replacement owns the exact literal draft");
            }
            void Paste(string text, bool asText = false, bool rich = false)
            {
                if (rich)
                {
                    var data = new DataTransfer();
                    var item = new DataTransferItem();
                    item.SetText(text);
                    item.Set(DataFormat.CreateStringPlatformFormat("text/html"), "<p>one</p><p>two</p>");
                    data.Add(item);
                    clipboard.SetDataAsync(data).GetAwaiter().GetResult();
                    using var actual = clipboard.TryGetDataAsync().GetAwaiter().GetResult();
                    Require(actual is not null && actual.Formats.Contains(DataFormat.CreateStringPlatformFormat("text/html")),
                        "actual clipboard contains the independent HTML flavor");
                }
                else clipboard.SetTextAsync(text).GetAwaiter().GetResult();
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == text && editor.IsFocused &&
                    !vm.IsAttachmentImporting, "exact clipboard text and focused owner precede actual paste");
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                if (asText) mod |= RawInputModifiers.Shift;
                host.KeyPress(Key.V, mod, PhysicalKey.V, null); host.KeyRelease(Key.V, mod, PhysicalKey.V, null);
                Pump(180); Wait(() => !vm.IsAttachmentImporting, "actual clipboard intake settles");
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == text, "clipboard bytes not changed");
            }
            void Undo(string text)
            {
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                host.KeyPress(Key.Z, mod, PhysicalKey.Z, "z"); host.KeyRelease(Key.Z, mod, PhysicalKey.Z, "z"); Pump(100);
                Require(editor.Text == text && vm.ComposerText == text && editor.IsFocused,
                    "one physical Undo restores the whole paste");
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
