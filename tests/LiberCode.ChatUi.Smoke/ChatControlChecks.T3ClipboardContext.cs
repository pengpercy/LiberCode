using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3NativeClipboardContext()
    {
        const string text = "<script> & can't find café";
        const string json = """
            {"version":1,"source":{"environmentId":"fixture-only","threadId":"foreign-label"},"records":[
            {"version":1,"kind":"terminal","contextId":"terminal","label":"Build","terminalId":"main",
            "terminalLabel":"Main","lineStart":1,"lineEnd":1,"text":"<script> & can't find café"},
            {"version":1,"kind":"file","contextId":"unknown","label":"malformed"}]}
            """;
        var fragment = ComposerContextClipboard.Decode(json)!;
        var fragmentFormat = DataFormat.CreateStringApplicationFormat("libercode-composer-context");
        var htmlFormat = DataFormat.CreateStringPlatformFormat(
            OperatingSystem.IsMacOS() ? "public.html" : OperatingSystem.IsWindows() ? "HTML Format" : "text/html");
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("fixture", "Fixture", "Clipboard test", Selection);
        var alternate = engine.CreateThread("fixture", "Fixture", "Different draft", Selection);
        var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var composer = new Composer { DataContext = vm };
        var window = new Window { Width = 880, Height = 580, Content = composer };
        window.Show();
        try
        {
            Pump(140);
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            var clipboard = window.Clipboard!;
            Require(editor.Focus(), "focus the real composer before using synthetic clipboard data");
            Put(text, ComposerContextClipboard.EncodeHtml(text, fragment));
            KeyPress(Key.V, PhysicalKey.V);
            Require(vm.ComposerText == text, "HTML provenance is never parsed as draft content");
            SelectAll();
            KeyPress(Key.C, PhysicalKey.C);
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == text &&
                ComposerContextClipboard.Decode(clipboard.TryGetValueAsync(fragmentFormat).GetAwaiter().GetResult()) == fragment,
                "native copy reproduces valid metadata from the exact pasted range along with unchanged plain text");
            Put("different ordinary text", ComposerContextClipboard.EncodeHtml(text, fragment));
            SelectAll();
            KeyPress(Key.V, PhysicalKey.V);
            SelectAll();
            KeyPress(Key.C, PhysicalKey.C);
            Require(vm.ComposerText == "different ordinary text" && clipboard.TryGetValueAsync(fragmentFormat)
                .GetAwaiter().GetResult() is null, "mismatched provenance cannot rewrite text or follow native copy");

            Put(text, ComposerContextClipboard.EncodeHtml(text, fragment));
            SelectAll();
            KeyPress(Key.V, PhysicalKey.V);
            vm.ActiveThread = alternate;
            Pump(90);
            editor.Text = text;
            editor.Focus();
            SelectAll();
            KeyPress(Key.C, PhysicalKey.C);
            Require(clipboard.TryGetValueAsync(fragmentFormat).GetAwaiter().GetResult() is null &&
                vm.Attachments.Count == 0 && engine.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                engine.GetThread(alternate.ThreadId)!.Turns.Count == 0,
                "metadata neither crosses the draft boundary nor attaches or dispatches content");

            void Put(string plain, string html)
            {
                var item = new DataTransferItem();
                item.SetText(plain);
                item.Set(htmlFormat, html);
                var transfer = new DataTransfer();
                transfer.Add(item);
                clipboard.SetDataAsync(transfer).GetAwaiter().GetResult();
            }
            void SelectAll()
            {
                editor.SelectionStart = 0;
                editor.SelectionEnd = editor.Text!.Length;
            }
            void KeyPress(Key key, PhysicalKey physical)
            {
                var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(key, modifier, physical, null);
                window.KeyRelease(key, modifier, physical, null);
                Pump(170);
            }
        }
        finally { window.Close(); }
        Console.WriteLine("Composer context clipboard: real native paste/copy, bounded metadata, literal text and no cross-draft leakage.");
    }
}
