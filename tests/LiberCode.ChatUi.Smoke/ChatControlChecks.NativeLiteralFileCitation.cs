using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLiteralFileCitation()
    {
        Require(OperatingSystem.IsLinux(), "literal colon names are tested on a real Linux checkout");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-literal-citation-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "store.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var root = fixture.CreateSubdirectory("checkout").FullName;
            var other = fixture.CreateSubdirectory("other").FullName;
            var authorized = Path.Combine(root, "report:42");
            var foreign = Path.Combine(other, "report:42");
            var pending = Path.Combine(root, "later:42");
            var positional = Path.Combine(root, "position:42");
            var unauthorized = Path.Combine(root, "unlisted:42");
            File.WriteAllText(authorized, "first line of literal file\n");
            File.WriteAllText(Path.Combine(root, "report"), "wrong exact basename");
            File.WriteAllText(foreign, "outside checkout");
            File.WriteAllText(pending, "pending exact file");
            File.WriteAllText(positional, "cannot promote positional reference");
            File.WriteAllText(unauthorized, "unlisted physical file");
            const string project = "literal-file-fixture";
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Fixture", "Source", Selection);
            var sibling = store.CreateThread(project, "Fixture", "Other", Selection);
            var reply = $"Relative: \u0060report:42\u0060\n\nAbsolute: \u0060{authorized}\u0060\n\nLater: \u0060later:42\u0060\n\n" +
                $"No chip: \u0060{foreign}\u0060, \u0060unlisted:42\u0060, \u0060../checkout/report:42\u0060, \u0060position:42\u0060.";
            InlineFileReference[] files =
            [
                new("report:42", authorized, null, "", "TXT"),
                new("report:42", foreign, null, "", "TXT"),
                new("later:42", pending, null, "", "TXT"),
                new("position:42", positional, "1", "", "TXT"),
            ];
            store.AppendTurn(thread.ThreadId, "Show the literal path", reply, Selection, files: files);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            var turn = vm.ActiveTurns.Single();
            var body = new MarkdownBody { Turn = turn, SourceText = turn.AssistantDisplayMarkdown, OpenChatLinksExternally = true };
            var window = new Window { Width = 1200, Height = 620, Content = body, DataContext = vm };
            var browser = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, browser.Add);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Show();
            try
            {
                Pump(200);
                var blocks = body.GetVisualDescendants().OfType<FindTextBlock>().Where(x => x.IsEffectivelyVisible).ToArray();
                Require(blocks.Length == 4 && vm.OpenFiles.Count == 0 && body.SourceText == reply,
                    "Literal-file preflight: real owned Markdown and local fixture mounted without navigation.");
                Console.WriteLine("Literal-file preflight: real owned Markdown and local fixture mounted without navigation.");
                var chips = body.GetVisualDescendants().OfType<InlineFileChip>().Where(x => x.IsEffectivelyVisible).ToArray();
                Require(chips.Count(x => x.File?.FullPath == authorized) == 2,
                    "W1219 red: both raw spellings must produce exact colon-basename file chips");
                Require(chips.Length == 3 && chips.All(x => x.File?.LineRange is null && x.File?.Column is null) &&
                    !blocks[^1].GetVisualDescendants().OfType<InlineFileChip>().Any(x => x.IsEffectivelyVisible),
                    "Unlisted, outside-root, traversal and positional references cannot become literal chips.");
                Button ButtonFor(InlineFileChip chip) => chip.GetVisualDescendants().OfType<Button>().Single();
                var labels = chips.Where(x => x.File?.FullPath == authorized).Select(ButtonFor)
                    .ToDictionary(x => AutomationProperties.GetName(x)!, StringComparer.Ordinal);
                Require(labels.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(new[] { "report:42", authorized }) &&
                    labels.Values.All(x => x.IsEffectivelyEnabled), "Exact original relative and absolute labels are visible.");
                var verifier = typeof(MainWindowViewModel).GetProperty("EditorCitationVerifier", hidden)!;
                var original = (Func<string, string, IReadOnlyList<string>, CancellationToken, Task<string?>>)verifier.GetValue(vm)!;
                var requests = new List<string>();
                var blocked = false;
                var resumed = false;
                async Task<string?> Verify(string path, string checkout, IReadOnlyList<string> roots, CancellationToken token)
                {
                    Require(checkout == root && roots.SequenceEqual(new[] { root }),
                        "The production verifier receives only the current owned root.");
                    requests.Add(path);
                    var value = await original(path, checkout, roots, token);
                    Require(value is { Length: > 0 }, "Ordinary file identity verified the actual exact fixture before proceeding.");
                    if (path == pending)
                    {
                        blocked = true;
                        await gate.Task;
                        resumed = true;
                    }
                    return value;
                }
                verifier.SetValue(vm, (Func<string, string, IReadOnlyList<string>, CancellationToken, Task<string?>>)Verify);
                bool ExactSourceOpen() => vm.ActiveInspectorFile is { LineRange: null, Column: null } opened &&
                    opened.FullPath == authorized && vm.OpenFiles.Count == 1 &&
                    vm.InspectorFileLines.Any(x => x.Number == 1 && x.Text == "first line of literal file");
                Click(window, labels["report:42"]);
                for (var i = 0; i < 100 && !ExactSourceOpen(); i++) Pump(20);
                Require(ExactSourceOpen(), "Physical relative click opened the actual literal source, not the numeric-position decoy.");
                vm.CloseFileCommand.Execute(vm.ActiveInspectorFile);
                for (var i = 0; i < 100 && vm.OpenFiles.Count != 0; i++) Pump(20);
                Require(vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0,
                    "The prior file is closed before testing the absolute click.");
                Click(window, labels[authorized]);
                for (var i = 0; i < 100 && !ExactSourceOpen(); i++) Pump(20);
                Require(requests.SequenceEqual(new[] { authorized, authorized }) && ExactSourceOpen(),
                    "Physical absolute click independently opens the actual exact source, without a line jump.");
                Click(window, ButtonFor(chips.Single(x => x.File?.FullPath == pending)));
                for (var i = 0; i < 100 && !blocked; i++) Pump(20);
                Require(blocked, "The actual late pointer click reached the ordinary-file verification boundary.");
                vm.ActiveThread = store.GetThread(sibling.ThreadId);
                gate.TrySetResult();
                for (var i = 0; i < 100 && !resumed; i++) Pump(20);
                Pump(100);
                Require(resumed && vm.ActiveThread?.ThreadId == sibling.ThreadId &&
                    !vm.OpenFiles.Any(x => x.FullPath == pending) && requests.SequenceEqual(new[] { authorized, authorized, pending }) &&
                    browser.Count == 0 && body.SourceText == reply,
                    "Stale verification cannot navigate after a visit switch; untouched transcript and no external open.");
                Console.WriteLine("Literal-file accepted: relative and absolute physical clicks use the exact colon basename and late owner changes cancel.");
            }
            finally
            {
                gate.TrySetResult();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
