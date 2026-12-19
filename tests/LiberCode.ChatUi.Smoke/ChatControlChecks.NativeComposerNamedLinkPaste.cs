using System.Reflection;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task NativeComposerNamedLinkPaste()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-composer-named-link-paste";
        const string plain = "Guide: Guide, Guide.";
        const string html = "<p>Guide: <a href=\"https://example.com/start\">Guide</a>, <a href=\"https://example.com/end\">Guide</a>.</p>";
        const string intended = "Guide: [Guide](https://example.com/start), [Guide](https://example.com/end).";
        const string peer = "Do not alter the other draft.";
        using var directory = new TempInspectorFindDirectory();
        var database = Path.Combine(directory.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(database);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, directory.Root.FullName);
        var thread = store.CreateThread(project, "Fixture", "Link paste", Selection);
        var unrelated = store.CreateThread(project, "Fixture", "Existing draft", Selection);
        store.WriteComposerDraft(unrelated.ThreadId, peer);
        var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1200, Height = 820, DataContext = vm };
        try
        {
            window.Show();
            window.Activate();
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var editor = composer.FindControl<TextBox>("MessageInput")!;
            WaitFor(() => editor.IsEffectivelyVisible && editor.IsEffectivelyEnabled && vm.ActiveThread?.ThreadId == thread.ThreadId,
                "actual writable local conversation composer is mounted");
            Require(editor.IsFocused || editor.Focus(), "a physical paste must target the real main composer");
            Require(string.IsNullOrEmpty(editor.Text) && vm.ComposerText.Length == 0 &&
                string.IsNullOrEmpty(observer.ReadComposerDraft(thread.ThreadId)) &&
                editor.CaretIndex == 0 && editor.SelectionStart == 0 && editor.SelectionEnd == 0,
                "the exact native target is an empty local draft and collapsed caret");

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native test clipboard");
            var format = DataFormat.CreateStringPlatformFormat("text/html");
            var item = new DataTransferItem();
            item.SetText(plain);
            item.Set(format, html);
            var transfer = new DataTransfer();
            transfer.Add(item);
            await clipboard.SetDataAsync(transfer);
            using (var data = await clipboard.TryGetDataAsync())
                Require(data is not null && await data.TryGetValueAsync(format) == html,
                    "isolated clipboard actually returns the exact HTML flavor");
            Require(await clipboard.TryGetTextAsync() == plain, "isolated clipboard returns the independent exact ordinary text flavor");
            var modifier = ClipboardModifier(Key.V);
            window.KeyPress(Key.V, modifier, PhysicalKey.V, null);
            window.KeyRelease(Key.V, modifier, PhysicalKey.V, null);
            var limit = System.Diagnostics.Stopwatch.StartNew();
            while (limit.Elapsed < TimeSpan.FromSeconds(5) &&
                (editor.Text is not (plain or intended) || observer.ReadComposerDraft(thread.ThreadId) != editor.Text))
            {
                using var tick = new CancellationTokenSource(TimeSpan.FromMilliseconds(35));
                Dispatcher.UIThread.MainLoop(tick.Token);
                Pump(10);
            }
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var exact = editor.Text;
            var restored = reopened.ReadComposerDraft(thread.ThreadId);
            Require(exact is (plain or intended) && restored == exact && vm.ComposerText == exact &&
                editor.CaretIndex == exact.Length && editor.SelectionStart == exact.Length && editor.SelectionEnd == exact.Length &&
                reopened.GetThread(thread.ThreadId)!.Turns.Count == 0 && reopened.ReadComposerQueue().Count == 0 &&
                (reopened.ReadFullComposerDraftState(thread.ThreadId)?.Attachments.Count ?? 0) == 0 &&
                reopened.ReadComposerDraft(unrelated.ThreadId) == peer,
                "actual native paste persisted one recognized result, cursor, unchanged peer and no action");
            Console.WriteLine("Native named link paste preflight: empty owned composer, exact dual MIME paste, native caret and SQLite.");
            Require(exact == intended && Encoding.UTF8.GetBytes(restored!).SequenceEqual(Encoding.UTF8.GetBytes(intended)),
                "W1189 red: ordinary native Paste must retain both exact distinct link targets without linking the leading Guide.");
            Console.WriteLine("Native named link paste accepted: repeated exact distinct destinations and unlinked leading text persist.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
