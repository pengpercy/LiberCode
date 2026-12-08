using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3NativeComposerTrigger()
    {
        var directory = Directory.CreateTempSubdirectory("libercode-native-composer-trigger-");
        try
        {
            var root = Directory.CreateDirectory(Path.Combine(directory.FullName, "first")).FullName;
            var different = Directory.CreateDirectory(Path.Combine(directory.FullName, "different")).FullName;
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("one", "One", "Composer scope", Selection);
            var side = engine.CreateThread("one", "One", "Side draft target", Selection);
            var other = engine.CreateThread("two", "Two", "Different PR scope", Selection);
            var vm = new MainWindowViewModel(engine);
            ReplacePath("one", root);
            ReplacePath("two", different);
            vm.ActiveThread = thread;
            vm.OpenRelatedThreadCommand.Execute(side);
            Require(vm.IsSideReplyAvailable, "side fixture is the existing native selected thread, not a simulated provider");
            var remember = typeof(MainWindowViewModel).GetMethod("RememberComposerPullRequests",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            const string good = "https://example.invalid/team/repo/pull/8737";
            remember.Invoke(vm, [root, "example.invalid/team/repo", new[] {
                new PullRequestDetail(8737, "Offline PR", "OPEN", good, "team/repo", "fixture", "main", "fixture",
                    1, 2, 1, "", null),
                new PullRequestDetail(8738, "Different repo", "OPEN", "https://example.invalid/wrong/repo/pull/8738",
                    "team/repo", "fixture", "main", "fixture", 0, 0, 0, "", null)
            }]);
            var composer = new Composer { DataContext = vm };
            var window = new Window { Width = 880, Height = 650, Content = composer };
            window.Show();
            try
            {
                Pump(220);
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                var chat = vm.Settings.VisibleGroups.SelectMany(group => group.Pages).Single(page => page.Name == "Chat");
                chat.Cards.SelectMany(card => card.Rows).Single(row => row.Name == "发送消息").Value = "Enter";
                EnterDraft("see #8737 tail", "see #87".Length);
                Require(!vm.IsComposerMenuOpen && vm.ComposerText == "see #8737 tail",
                    "caret in the middle of a PR reference cannot offer destructive partial completion");
                EnterDraft("see #87\ttail", "see #87".Length);
                Require(vm.IsComposerMenuOpen && vm.ComposerSuggestions.Single().Label == "#8737",
                    "existing tab separates the authorized native PR query");
                Press(Key.Tab, PhysicalKey.Tab);
                var inserted = $"see [#8737]({good})\t";
                Require(vm.ComposerText == inserted + "tail" && editor.CaretIndex == inserted.Length,
                    "native PR insertion keeps exactly the existing tab and positions the caret after it");
                EnterDraft("日本語　(#87) tail", "日本語　(#87".Length);
                Require(vm.IsComposerMenuOpen && vm.ComposerSuggestions is [var pr] && pr.Label == "#8737",
                    "real native hash input after U+3000 offers only a valid PR already in the current repository snapshot");
                Press(Key.Tab, PhysicalKey.Tab);
                Require(vm.ComposerText == $"日本語　([#8737]({good}) ) tail",
                    "confirmed completion edits only the trigger and leaves the surrounding punctuation and neighboring text");
                Require(vm.Attachments.Count == 0 && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "PR completion is explicit draft text, not attachment, navigation or submission");
                vm.ActiveThread = other;
                Pump(110);
                EnterDraft("#8737");
                Require(!vm.IsComposerMenuOpen && vm.ComposerText == "#8737", "previous project PR is never suggested in another checkout");

                vm.OpenRelatedThreadCommand.Execute(other);
                EnterDraft("/side no writable target");
                Press(Key.Enter, PhysicalKey.Enter);
                Require(vm.ComposerText == "/side no writable target" && vm.AttachmentFeedback.Length > 0 &&
                    engine.GetThread(other.ThreadId)!.Turns.Count == 0,
                    "an explicit side command with no writable destination retains the draft and never sends to main");

                vm.ActiveThread = thread;
                vm.OpenRelatedThreadCommand.Execute(side);
                Pump(100);
                EnterDraft("/side\n    if ready:\n        print(\"go\")\n");
                Press(Key.Enter, PhysicalKey.Enter);
                Require(vm.ActiveRightPanelTab == "Side Thread" && vm.SideReply == "    if ready:\n        print(\"go\")" &&
                    vm.ComposerText == "", "native command prepares the existing side input, retaining indentation and not sending it");
                EnterDraft("/btw keep this if a side draft is already present");
                Press(Key.Enter, PhysicalKey.Enter);
                Require(vm.SideReply == "    if ready:\n        print(\"go\")" && vm.ComposerText.StartsWith("/btw", StringComparison.Ordinal) &&
                    engine.GetThread(thread.ThreadId)!.Turns.Count == 0 && engine.GetThread(side.ThreadId)!.Turns.Count == 0,
                    "existing side text and original main draft are both preserved; no provider is invoked");

                void EnterDraft(string value, int? caret = null)
                {
                    Require(editor.Focus(), "focus actual editor");
                    editor.Text = value;
                    editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = caret ?? value.Length;
                    Pump(120);
                }

                void Press(Key key, PhysicalKey physical)
                {
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                    Pump(160);
                }
            }
            finally { window.Close(); }

            void ReplacePath(string id, string path)
            {
                var project = vm.Projects.Single(item => item.Id == id);
                vm.Projects[vm.Projects.IndexOf(project)] = new(id, project.Name, project.Device, path);
            }
        }
        finally { directory.Delete(recursive: true); }
        Console.WriteLine("Composer trigger: same-repository PR, exact native completion range, and unsent side draft.");
        T3NativeComposerPullRequestMatches();
    }
}
