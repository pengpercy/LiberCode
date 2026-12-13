using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // copyPromptLink.test.ts:12, :38. Synthetic text markers, not attached files.
    internal static void NativeDraftPromptLink()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string question = "Why does ![screenshot.png](t3-context://v1/image/image_abc) look wrong?";
        const string id = "a123456789abcdef0123456789abcdef";
        const string details = "    if ready:\n        print(\"go\")\n    [Build](t3-context://v1/terminal/" + id +
            ") [fix.cs L8](t3-context://v1/review-comment/review-comment_" + id + ") [note.md](private/repo/note.md)\n";
        const string sentinel = "headless-clipboard-sentinel";
        var dir = Directory.CreateTempSubdirectory("libercode-local-link-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(dir.FullName, "workspace.db"));
            store.WriteSetting("project.location:local-copy", dir.FullName);
            store.WriteSetting("client.composer.sendShortcut", "mod-enter");
            var owner = store.CreateThread("local-copy", "Fixture", "Draft", Selection);
            var other = store.CreateThread("local-copy", "Fixture", "Other draft", Selection);
            store.WriteComposerDraft(owner.ThreadId, question);
            store.WriteComposerDraft(other.ThreadId, details);
            var vm = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 940, Height = 720, Content = composer };
            window.Show();
            try
            {
                Pump(190);
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var menu = input.ContextMenu!;
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
                Require(input.Text == question && vm.ComposerText == question && input.Focus(), "the unsent marker is visible on its original editor");
                Copy("Why does screenshot.png look wrong?");
                var stale = Open();
                menu.Close();
                vm.SelectThreadCommand.Execute(other);
                WaitFor(() => vm.ActiveThread?.ThreadId == other.ThreadId && input.Text == details, "another draft takes ownership of the same editor");
                stale.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Pump(60);
                Require(Read() == sentinel, "a command from the first menu cannot copy the next owner's prompt");
                Copy("    if ready:\n        print(\"go\")\n    Build fix.cs L8 note.md");
                Require(store.ReadComposerDraft(owner.ThreadId) == question && store.ReadComposerDraft(other.ThreadId) == details &&
                    vm.ComposerText == details && input.Text == details && vm.Attachments.Count == 0,
                    "copying labels preserves both drafts and does not materialize references");

                foreach (var rejected in new[]
                {
                    "[Other](t3-context://v1/other/private_id)", "![private/path.png](t3-context://v1/image/image_abc)",
                    "![raw](data:image/png;base64,U0VDUkVU)", "[bad](t3-context://v1/terminal/private_id?x=1)"
                })
                {
                    vm.ComposerText = rejected;
                    Pump(80);
                    var invalid = Open();
                    Require(!invalid.IsEnabled, "unresolved internal data does not offer a link");
                    invalid.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    menu.Close();
                    Pump(60);
                    Require(Read() == sentinel && input.Text == rejected, "rejected copies leave the clipboard and draft alone");
                }
                Require(store.GetThread(owner.ThreadId)?.Turns.Count == 0 && store.GetThread(other.ThreadId)?.Turns.Count == 0 &&
                    store.ReadComposerQueue().Count == 0 && !window.OwnedWindows.Any(x => x.IsVisible), "no send, queue or navigation");

                string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                MenuItem Open()
                {
                    clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                    input.Focus();
                    var at = Center(input, window);
                    window.MouseMove(at);
                    window.MouseDown(at, MouseButton.Right);
                    window.MouseUp(at, MouseButton.Right);
                    Pump(130);
                    var import = menu.Items.OfType<MenuItem>().Single(x => x.Name == "ReviewPromptShare");
                    Require(menu.IsOpen && import.IsEnabled && import.Header is "导入提示分享链接" or "Import prompt share link" &&
                        Read() == sentinel, "right click initializes the composer menu and opening it copies nothing");
                    var action = menu.Items.OfType<MenuItem>().SingleOrDefault(x => x.Name == "CopyDraftPromptLink");
                    Require(action is not null, "the unsent draft menu is missing Copy prompt link");
                    Require(action!.Header is "复制提示词链接" or "Copy prompt link", "the copy item uses the localized action");
                    return action!;
                }
                void Copy(string expected)
                {
                    var action = Open();
                    var clicks = 0;
                    action.Click += (_, _) => clicks++;
                    Require(action.IsEnabled && action.Focus(), "the actual menu item accepts keyboard focus");
                    Pump(35);
                    var host = TopLevel.GetTopLevel(action)!;
                    host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Pump(140);
                    var link = Read();
                    Require(clicks == 1 && !menu.IsOpen, "Enter clicks the focused menu item once and dismisses it");
                    Console.WriteLine($"W851 copy clicks={clicks} closed={!menu.IsOpen} exact={link == "https://app.t3.codes/new?prompt=" + Uri.EscapeDataString(expected)} labels={PromptSharePreviewParser.Parse(link).Preview?.Body == expected}");
                    Require(link == "https://app.t3.codes/new?prompt=" + Uri.EscapeDataString(expected) &&
                        PromptSharePreviewParser.Parse(link).Preview?.Body == expected, "only visible labels and indented text round-trip in the prompt parameter");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
                Pump(60);
            }
        }
        finally { dir.Delete(recursive: true); }
    }
}
