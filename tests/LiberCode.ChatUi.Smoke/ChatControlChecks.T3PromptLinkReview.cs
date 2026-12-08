using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3NativePromptLinkReview()
    {
        const string expected = "    first line\n        second line";
        var dir = Directory.CreateTempSubdirectory("libercode-prompt-link-review-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(dir.FullName, "workspace.db"));
            store.WriteSetting("project.location:prompt-fixture", dir.FullName);
            var thread = store.CreateThread("prompt-fixture", "Fixture", "Prompt link fixture", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 930, Height = 680, Content = composer };
            window.Show();
            try
            {
                Pump(200);
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                var menu = editor.ContextMenu!;
                menu.Open(editor);
                Pump(120);
                var import = menu.Items.OfType<MenuItem>().Single(item => item.Name == "ReviewPromptShare");
                Require(import.IsEnabled, "the real composer import menu requires the registered local destination");
                menu.Close();
                import.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump(160);
                var dialog = window.OwnedWindows.Single(owned => owned.IsVisible);
                T Find<T>(string name) where T : Control => dialog.GetVisualDescendants().OfType<T>()
                    .Single(control => control.Name == name);
                var link = Find<TextBox>("PromptShareLink");
                var preview = Find<Button>("PromptSharePreview");
                var apply = Find<Button>("PromptShareApply");
                var body = Find<TextBox>("PromptShareBody");

                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Headless clipboard unavailable.");
                CopyFixtureLink("\n    first line\u200b\n        second line\n");
                link.Text = clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                Pump(100);
                Require(!apply.IsEnabled && store.ReadComposerDraft(thread.ThreadId) is null,
                    "putting a share link in the explicit import dialog does not apply anything");
                Click(dialog, preview);
                Require(body.Text == expected && apply.IsEnabled && vm.ComposerText == "" &&
                    store.ReadComposerDraft(thread.ThreadId) is null,
                    "compiled dialog previews exact normalized indentation without writing a draft");

                link.Text = "https://app.t3.codes/env-1/thread-1?prompt=foreign";
                Pump(120);
                Require(!apply.IsEnabled && !body.IsVisible, "editing link invalidates the previous confirmation");
                Click(dialog, preview);
                Require(!apply.IsEnabled && vm.ActiveThread?.ThreadId == thread.ThreadId,
                    "an environment/thread URL does not navigate or fill the local composer");
                link.Text = clipboard.TryGetTextAsync().GetAwaiter().GetResult() +
                    "&repo=owner%2Frepo&provider=Codex&model=other&panel=diff";
                Pump(110);
                Click(dialog, preview);
                Click(dialog, apply);
                Require(vm.ComposerText == expected && store.ReadComposerDraft(thread.ThreadId) == expected &&
                    store.GetThread(thread.ThreadId)?.Turns.Count == 0 && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    vm.SelectedModel?.Id != "other" && vm.Attachments.Count == 0,
                    "explicit confirmation saves only the prompt to the existing empty local draft, without sending or routing");

                void CopyFixtureLink(string raw)
                {
                    var copy = PromptShareLink.Create(raw) ?? throw new InvalidOperationException("fixture link not created");
                    clipboard.SetTextAsync(copy).GetAwaiter().GetResult();
                }
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
                Pump(100);
            }
        }
        finally { dir.Delete(recursive: true); }
        Console.WriteLine("Prompt links: real scoped native review, invalidated stale preview, confirmed SQLite draft, and no routing or send.");
    }
}
