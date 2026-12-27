using System.Reflection;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMarkdownTaskDuplicateFrozen()
    {
        // Frozen markdownTaskList.test.ts:47. Native editable previews own
        // literal source rows instead of exposing a mobile label/index API.
        const string separated = "- [ ] Same\n\n```txt\nx\n```\n\n- [ ] Same";
        const string adjacent = "- [ ] Same\n- [ ] Same\n\n```\nx\n```\n\n- [x] Same\n";
        (string Text, int[] Rows, int[] Offsets, bool[] States)[] documents =
        [
            (separated, [0, 6], [2, 28], [false, false]),
            (adjacent, [0, 1, 7], [2, 13, 36], [false, false, true]),
        ];
        foreach (var doc in documents)
            for (var index = 0; index < doc.Rows.Length; index++)
            {
                var expected = ToggleAt(doc.Text, doc.Offsets[index], !doc.States[index]);
                Require(TranscriptMarkdown.SetRenderedTask(doc.Text, doc.Rows[index], !doc.States[index]) == expected &&
                    TranscriptMarkdown.SetRenderedTask(doc.Text, doc.Rows[index], doc.States[index]) is null,
                    "the actual production source-row setter changes exactly the frozen opening marker offset plus one and refuses unchanged state");
            }
        Console.WriteLine("Native duplicate tasks preflight: exact frozen documents and actual rendered-row setter offsets 2,28 and 2,13,36.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("libercode-markdown-frozen-duplicates-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("project").FullName;
            var files = new[] { Path.Combine(root, "separated.md"), Path.Combine(root, "adjacent.md") };
            for (var i = 0; i < files.Length; i++) File.WriteAllText(files[i], documents[i].Text);
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "state.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:task-duplicates", root);
            var thread = store.CreateThread("task-duplicates", "Fixture", "Duplicate tasks", Selection);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var writes = new List<(string Path, string Before, string After)>();
            Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer =
                (snapshot, text, token) =>
                {
                    writes.Add((snapshot.FilePath, snapshot.Text, text));
                    return WorkspaceTextEdit.SaveAsync(snapshot, text, token);
                };
            typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(vm, writer);
            var panel = new RightPanelTabs { DataContext = vm };
            var hostWindow = window = new Window { Width = 850, Height = 710, DataContext = vm, Content = panel };
            hostWindow.Show();
            var preview = panel.FindControl<Border>("InspectorMarkdownHost")!;
            var edit = panel.FindControl<Button>("EditInspectorText")!;
            var toggle = panel.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle")!;
            var cancel = panel.FindControl<Button>("CancelInspectorTextEdit")!;
            var count = 0;
            for (var fileIndex = 0; fileIndex < files.Length; fileIndex++)
            {
                var path = files[fileIndex];
                var doc = documents[fileIndex];
                var expected = doc.Text;
                var states = doc.States.ToArray();
                vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference(Path.GetFileName(path), path, null, "", ""));
                WaitFor(() => vm.CanStartInspectorTextEdit && vm.ActiveInspectorFile?.FullPath == path,
                    "exact temporary registered Markdown source is editable");
                Press(edit);
                WaitFor(() => vm.InspectorTextDraft == expected && vm.CanReloadInspectorText,
                    "complete source edit visit owns the precise frozen bytes");
                Press(toggle);
                WaitFor(() => Ready(expected, states), "actual preview has only the native enabled Same tasks, excluding fenced text");
                Require(writes.Count == count && File.ReadAllBytes(path).SequenceEqual(Encoding.UTF8.GetBytes(expected)),
                    "mounting the exact frozen document performs no write");
                for (var index = 0; index < states.Length; index++)
                {
                    var before = expected;
                    var target = Boxes()[index];
                    var clicks = 0;
                    target.Click += (_, _) => clicks++;
                    states[index] = !states[index];
                    expected = ToggleAt(before, doc.Offsets[index], states[index]);
                    var expectedCount = ++count;
                    Press(target);
                    WaitFor(() => writes.Count == expectedCount && vm.CanReloadInspectorText &&
                        vm.InspectorTextDraft == expected && File.ReadAllText(path) == expected && Ready(expected, states),
                        "one physical click saves only the selected duplicate's exact frozen marker");
                    Require(clicks == 1 && writes[^1] == (path, before, expected) &&
                        File.ReadAllBytes(path).SequenceEqual(Encoding.UTF8.GetBytes(expected)),
                        "ordinary guarded writer persisted only the selected source marker byte");
                }
                Pump(550);
                Require(writes.Count == count && File.ReadAllText(path) == expected, "no delayed duplicate write after settling");
                Press(cancel);
            }
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(Path.Combine(fixture.FullName, "state.db"));
            Require(count == 5 && writes.Count == count && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerQueue().Count == 0 &&
                File.ReadAllText(files[0]) == "- [x] Same\n\n```txt\nx\n```\n\n- [x] Same" &&
                File.ReadAllText(files[1]) == "- [x] Same\n- [x] Same\n\n```\nx\n```\n\n- [ ] Same\n",
                "all five distinct native tasks persisted, code fences and unrelated local session/queue unchanged");
            Console.WriteLine("Native duplicate tasks accepted: actual five physical Same checkbox clicks saved exact frozen offsets across fences, no unrelated write or send.");

            CheckBox[] Boxes() => preview.GetVisualDescendants().OfType<CheckBox>().Where(box => box.IsEffectivelyVisible).ToArray();
            bool Ready(string text, bool[] expectedStates) => preview is { IsEffectivelyVisible: true, Child: MarkdownBody body } &&
                body.SourceText == text && Boxes().Length == expectedStates.Length &&
                Boxes().Select(box => box.IsChecked).SequenceEqual(expectedStates.Select(state => (bool?)state)) &&
                Boxes().All(box => box.IsEffectivelyEnabled && AutomationProperties.GetName(box) == "Same");
            void Press(Button button)
            {
                button.BringIntoView();
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 &&
                    hostWindow.InputHitTest(Center(button, hostWindow)) is Avalonia.Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "the intended mounted control owns its physical pointer target");
                Click(hostWindow, button);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            fixture.Delete(recursive: true);
        }

        static string ToggleAt(string text, int offset, bool done) =>
            string.Concat(text.AsSpan(0, offset + 1), done ? "x" : " ", text.AsSpan(offset + 2));
    }
}
