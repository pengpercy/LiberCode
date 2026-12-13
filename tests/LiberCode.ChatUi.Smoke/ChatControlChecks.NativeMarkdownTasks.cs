using System.Reflection;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMarkdownTaskSave(bool continuation = false)
    {
        // Frozen T3 FilePreviewPanel.browser.test.tsx:676, complete local Markdown read.
        var fixture = Directory.CreateTempSubdirectory("libercode-inspector-task-");
        SqliteOrchestrationEngine? store = null;
        MainWindowViewModel? workspace = null;
        Window? window = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var checkout = fixture.CreateSubdirectory("local-source").FullName;
            var path = Path.Combine(checkout, "tasks.md");
            // Frozen markdownTaskList.test.ts:36. The final label is on its next line,
            // after an identical task and a fenced example that must stay literal.
            const string prefix = "- [ ] Task\r\n\r\n~~~md\n- [ ]\n  Task\n~~~\r\n\r\n";
            var original = continuation ? prefix + "- [ ]\n  Task" : "- [ ] Keep the rest of this file\n";
            var updated = continuation ? prefix + "- [x]\n  Task" : "- [x] Keep the rest of this file\n";
            var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: continuation);
            File.WriteAllText(path, original, encoding);
            store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            store.WriteSetting("project.location:task-fixture", checkout);
            var conversation = store.CreateThread("task-fixture", "Fixture", "Checklist", Selection);
            workspace = new MainWindowViewModel(store) { ActiveThread = conversation };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var writes = new List<(string Path, string Text)>();
            Func<WorkspaceTextSnapshot, string, CancellationToken, Task<WorkspaceTextSaveOutcome>> writer =
                (snapshot, contents, token) =>
                {
                    writes.Add((snapshot.FilePath, contents));
                    return WorkspaceTextEdit.SaveAsync(snapshot, contents, token);
                };
            typeof(MainWindowViewModel).GetField("_writeInspectorText", hidden)!.SetValue(workspace, writer);
            var inspector = new RightPanelTabs { DataContext = workspace };
            window = new Window { Width = 810, Height = 585, DataContext = workspace, Content = inspector };
            window.Show();
            workspace.OpenFileInRightPanelCommand.Execute(new InlineFileReference("tasks.md", path, null, "", ""));
            Await(() => workspace.InspectorFileText.Contains(continuation ? "Task" : original.TrimEnd(), StringComparison.Ordinal) && workspace.CanStartInspectorTextEdit,
                "the real native preview loads an editable temporary local source file");
            var edit = inspector.FindControl<Button>("EditInspectorText")!;
            var editor = inspector.FindControl<TextBox>("InspectorTextEditor")!;
            Click(window, edit);
            Await(() => editor.IsEffectivelyVisible && editor.Text == original, "the actual native editor opens the first disk revision");
            var toggle = inspector.FindControl<ToggleButton>("InspectorMarkdownPreviewToggle");
            Require(toggle is { IsEffectivelyVisible: true, IsEnabled: true },
                "a complete Markdown file offers the native rendered task edit view");
            Click(window, toggle!);
            CheckBox[] Tasks() => inspector.GetVisualDescendants().OfType<MarkdownBody>()
                .Where(body => body.IsEffectivelyVisible).SelectMany(body => body.GetVisualDescendants().OfType<CheckBox>())
                .Where(box => box.IsEffectivelyVisible).ToArray();
            if (continuation)
            {
                Await(() => Tasks() is [{ IsChecked: false, IsEnabled: true }, { IsChecked: false, IsEnabled: true }] &&
                    Tasks().All(task => AutomationProperties.GetName(task) == "Task"),
                    "only the two real Task entries are enabled, including the label below the marker");
                Pump(550);
                var bytes = File.ReadAllBytes(path);
                Require(writes.Count == 0 && bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) && workspace.InspectorTextDraft == original,
                    "mounting the editable preview preserves the complete mixed-ending input and BOM");
                var target = Tasks()[1];
                var clicks = 0;
                target.Click += (_, _) => clicks++;
                Click(window, target);
                var unchanged = workspace.InspectorTextDraft == original;
                Require(clicks == 1 && workspace.InspectorTextDraft == updated && writes.Count == 0,
                    $"Continuation task: clicks={clicks}, unchanged={unchanged}, writes={writes.Count}");
                Await(() => writes.Count == 1 && !workspace.IsSavingInspectorText && File.ReadAllText(path) == updated,
                    "the normal editor saves the marker that owns the continuation");
                var expected = encoding.GetPreamble().Concat(encoding.GetBytes(updated));
                Require(writes.Single() == (Path.GetFullPath(path), updated) && File.ReadAllBytes(path).SequenceEqual(expected) &&
                    Tasks() is [{ IsChecked: false }, { IsChecked: true }], "only the second marker byte changes");
                Click(window, Tasks()[1]);
                Await(() => writes.Count == 2 && !workspace.IsSavingInspectorText && File.ReadAllBytes(path).SequenceEqual(bytes),
                    "unchecking through the refreshed preview restores every original byte");
                Click(window, toggle!);
                Require(editor.IsEffectivelyVisible && editor.Text == original && store.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                    "the same source editor sees the restored draft without sending");
                return;
            }
            Await(() => Tasks() is [{ IsChecked: false, IsEnabled: true }], "an editable task renders from the local file");
            Pump(550);
            Require(writes.Count == 0 && !editor.IsEffectivelyVisible, "mounting a preview never modifies the file");
            Click(window, Tasks().Single());
            Require(workspace.InspectorTextDraft == updated && writes.Count == 0,
                "the checkbox edits only the real draft before the existing debounce");
            Await(() => writes.Count == 1 && !workspace.IsSavingInspectorText && File.ReadAllText(path) == updated,
                "the ordinary file editor saves the toggled task");
            Pump(550);
            Require(writes.Single() == (Path.GetFullPath(path), updated) && Tasks() is [{ IsChecked: true }],
                "one click writes the exact complete Markdown contents once");
            Click(window, toggle!);
            Require(editor.IsEffectivelyVisible && editor.Text == updated, "source mode sees the same saved draft");

            const string duplicates = "- [ ] same\n- [ ] same\n\n```md\n- [ ] same\n```\n";
            const string second = "- [ ] same\n- [x] same\n\n```md\n- [ ] same\n```\n";
            File.WriteAllText(path, duplicates);
            Click(window, inspector.FindControl<Button>("ReloadInspectorText")!);
            Await(() => editor.Text == duplicates, "a new complete disk revision is loaded");
            Click(window, toggle!);
            Await(() => Tasks().Length == 2, "fenced examples are inert while duplicate task labels are independent");
            Click(window, Tasks()[1]);
            Await(() => writes.Count == 2 && !workspace.IsSavingInspectorText && File.ReadAllText(path) == second,
                "only the clicked task changes, even with an identical label");
            File.WriteAllText(path, "external revision\n");
            Click(window, Tasks()[1]);
            Await(() => writes.Count == 3 && !workspace.IsSavingInspectorText, "the same guarded writer detects a conflict");
            Click(window, toggle!);
            Require(File.ReadAllText(path) == "external revision\n" && editor.Text == duplicates &&
                workspace.InspectorTextDraft == duplicates && store.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                "the external edit stays on disk and the user's unsaved task stays in the source editor");
            Click(window, inspector.FindControl<Button>("CancelInspectorTextEdit")!, settleMs: 0);
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            store?.Dispose();
            fixture.Delete(recursive: true);
        }

        static void Await(Func<bool> ready, string reason)
        {
            for (var tick = 0; tick < 150 && !ready(); tick++) Pump(20);
            Require(ready(), reason);
        }
    }
}
