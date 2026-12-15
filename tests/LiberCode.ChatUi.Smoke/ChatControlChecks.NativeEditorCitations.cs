using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeEditorCitations()
    {
        var fixture = Directory.CreateTempSubdirectory("lc-editor-citation-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "store.db"));
            var root = fixture.CreateSubdirectory("repo").FullName;
            var owner = Path.Combine(root, "main file.cs");
            var foreign = Path.Combine(fixture.FullName, "foreign.cs");
            var pending = Path.Combine(root, "later.cs");
            var missing = Path.Combine(root, "unlisted.cs");
            File.WriteAllText(owner, "one\ntwo\nthree target\nfour\n");
            File.WriteAllText(foreign, "outside");
            File.WriteAllText(pending, "new target");
            File.WriteAllText(missing, "unlisted");
            const string project = "local-editor-fixture";
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Fixture", "Source", Selection);
            var sibling = store.CreateThread(project, "Fixture", "Next", Selection);
            var path = new Uri(owner).AbsolutePath;
            var reply = $"[code](vscode://file{path}:3:7) [alternate](cursor://file{new Uri(pending).AbsolutePath}:1) " +
                $"[foreign](vscodium://file{new Uri(foreign).AbsolutePath})\n\n" +
                $"[unlisted](cursor://file{new Uri(missing).AbsolutePath}) [suffix](cursor://file/main%20file.cs) " +
                $"[escape](vscode://file/x/%2e%2e{path}) [network](vscode://file//server/share/code.cs) " +
                $"[credentials](cursor://user@file{path}) [other](zed://file{path}) [bad](vscode://file{path}?launch=1)";
            InlineFileReference[] files = [new("main file.cs", owner, null, "", "CS"),
                new("later.cs", pending, null, "", "CS"), new("foreign.cs", foreign, null, "", "CS")];
            store.AppendTurn(thread.ThreadId, "Show source", reply, Selection, files: files);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            var turn = vm.ActiveTurns.Single();
            var body = new MarkdownBody { Turn = turn, SourceText = turn.AssistantDisplayMarkdown, OpenChatLinksExternally = true };
            // Stay mounted through a thread switch so a late click still reaches its old handler.
            var window = new Window { Width = 880, Height = 420, Content = body, DataContext = vm };
            var browser = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, browser.Add);
            window.Show();
            try
            {
                Pump(180);
                var chips = body.GetVisualDescendants().OfType<InlineFileChip>().Where(x => x.IsEffectivelyVisible).ToArray();
                Require(chips.Length == 3, "only exact recorded editor file links become inspector citations");
                Button ButtonFor(string file) => chips.Single(x => x.File?.FullPath == file)
                    .GetVisualDescendants().OfType<Button>().Single();
                var allow = ButtonFor(owner);
                var late = ButtonFor(pending);
                var deny = ButtonFor(foreign);
                Require(allow.IsEnabled && late.IsEnabled && !deny.IsEnabled && allow.ContextMenu is null &&
                    !body.GetVisualDescendants().OfType<Button>().Any(b => b.Classes.Contains("chatWebLink")) &&
                    ThreadFind.VisibleMarkdown(reply, files).StartsWith("main file.cs:3 later.cs:1 foreign.cs", StringComparison.Ordinal),
                    "native display and find use the same recorded labels, with no browser actions");
                deny.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(65);
                Require(vm.OpenFiles.Count == 0 && browser.Count == 0, "outside root remains inert even with a synthetic click");
                var verifier = typeof(MainWindowViewModel).GetProperty("EditorCitationVerifier",
                    BindingFlags.Instance | BindingFlags.NonPublic)!;
                var original = (Func<string, string, IReadOnlyList<string>, CancellationToken, Task<string?>>)verifier.GetValue(vm)!;
                Func<string, string, IReadOnlyList<string>, CancellationToken, Task<string?>> unavailable =
                    (_, _, _, _) => Task.FromException<string?>(new System.ComponentModel.Win32Exception(2, "stat fixture"));
                vm.AttachmentFeedback = "";
                verifier.SetValue(vm, unavailable);
                Click(window, late);
                Require(vm.OpenFiles.Count == 0 && vm.AttachmentFeedback.Length > 0 &&
                    !vm.AttachmentFeedback.Contains("stat fixture", StringComparison.Ordinal),
                    "stat startup failure is unavailable, not a dispatcher exception or an exposed system error");

                // Hold both real filesystem verifications, then deliver A first.
                // Checking only the Inspector request counter lets A suppress B.
                var releaseA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var entered = new List<string>();
                var returned = new List<string>();
                async Task<string?> Hold(string path, string checkout, IReadOnlyList<string> roots, CancellationToken token)
                {
                    entered.Add(path);
                    var identity = await original(path, checkout, roots, token);
                    await (path == pending ? releaseA : releaseB).Task;
                    returned.Add(path);
                    return identity;
                }

                verifier.SetValue(vm, (Func<string, string, IReadOnlyList<string>, CancellationToken, Task<string?>>)Hold);
                Click(window, late, 45);
                Click(window, allow, 45);
                Require(entered.SequenceEqual([pending, owner]) && vm.OpenFiles.Count == 0,
                    "both native pointer clicks started distinct Inspector checks before either finished");
                releaseA.SetResult();
                for (var i = 0; i < 80 && returned.Count == 0; i++) Pump(25);
                Require(returned.SequenceEqual([pending]) && vm.OpenFiles.Count == 0,
                    "earlier verification completing first cannot steal a pending later click");
                releaseB.SetResult();
                for (var i = 0; i < 100 && !vm.InspectorFileText.Contains("three target", StringComparison.Ordinal); i++) Pump(25);
                Require(returned.SequenceEqual([pending, owner]) && vm.AttachmentFeedback == "" &&
                    vm.ActiveInspectorFile is { LineRange: "L3", Column: 7 } selected && selected.FullPath == owner &&
                    vm.OpenFiles.Count == 1 && vm.InspectorFileText.Contains("three target", StringComparison.Ordinal) &&
                    browser.Count == 0, "the latest native click alone opens the exact local file and position in Inspector");
                verifier.SetValue(vm, original);

                if (!OperatingSystem.IsWindows())
                {
                    File.Delete(pending);
                    File.CreateSymbolicLink(pending, foreign);
                    Click(window, late, 185);
                    Require(vm.OpenFiles.Count == 1 && vm.ActiveInspectorFile?.FullPath == owner,
                        "a replaced target cannot introduce a symlink or open a new tab");
                    File.Delete(pending);
                    File.WriteAllText(pending, "new target");
                }

                vm.ActiveThread = sibling;
                Pump(100);
                late.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(170);
                Require(vm.ActiveThread?.ThreadId == sibling.ThreadId && vm.ActiveInspectorFile?.FullPath != pending &&
                    !vm.OpenFiles.Any(file => file.FullPath == pending) && browser.Count == 0,
                    "old editor citation cannot navigate after switching to a different thread in the very same checkout");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, []);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
