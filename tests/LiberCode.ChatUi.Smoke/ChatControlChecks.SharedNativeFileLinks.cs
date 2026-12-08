using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void SharedNativeFileLinks()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-file-links-actual-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "test.db"));
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var repo = fixture.CreateSubdirectory("repo");
            var first = Path.Combine(repo.CreateSubdirectory(Path.Combine("a", "src")).FullName, "same name.ts");
            var second = Path.Combine(repo.CreateSubdirectory(Path.Combine("b", "src")).FullName, "same name.ts");
            var foreign = Path.Combine(fixture.FullName, "foreign.ts");
            File.WriteAllText(first, "first line\nfirst-target\nfirst-last\n");
            File.WriteAllText(second, "second line\nsecond-target\nsecond-last\n");
            File.WriteAllText(foreign, "must not be loaded\n");
            store.WriteSetting("project.location:link-fixture", repo.FullName);
            var thread = store.CreateThread("link-fixture", "Fixture", "Shared lexical files", Selection);
            var firstLocalUrl = new Uri(first).AbsoluteUri.Replace("file://", "file://localhost", StringComparison.Ordinal);
            var markdown = $"[first]({firstLocalUrl}#L2C3)\n\n[second]({new Uri(second).AbsoluteUri}#L2-L3)\n\n" +
                $"[outside]({new Uri(foreign).AbsoluteUri}#L1)\n\n[share](file://share.invalid/sub/no-file.ts#L2)";
            store.AppendTurn(thread.ThreadId, "", markdown, Selection, files:
                [new("same name.ts", first, null, "", "TS"), new("same name.ts", second, null, "", "TS"),
                 new("foreign.ts", foreign, null, "", "TS")]);
            var loaded = store.GetThread(thread.ThreadId)!;
            var vm = new MainWindowViewModel(store) { ActiveThread = loaded };
            workspace = vm;
            var timeline = new MessagesTimeline { DataContext = vm };
            window = new Window { Width = 850, Height = 740, DataContext = vm, Content = timeline };
            window.Show();
            Pump(330);

            var chips = timeline.GetVisualDescendants().OfType<InlineFileChip>()
                .Where(chip => chip.IsEffectivelyVisible && chip.File is not null).ToDictionary(chip => chip.File!.FullPath);
            Require(chips.Count == 3 && !chips.Keys.Any(path => path.Contains("share.invalid", StringComparison.Ordinal)),
                "only known references produce native file chips, not an external file authority");
            var firstButton = (Button)chips[first].Content!;
            var secondButton = (Button)chips[second].Content!;
            Require(AutomationProperties.GetName(firstButton) == "same name.ts · a/src · L2:C3" &&
                AutomationProperties.GetName(secondButton) == "same name.ts · b/src · L2–3",
                $"actual native chips distinguish basename collisions and display column/range; got {AutomationProperties.GetName(firstButton)} / {AutomationProperties.GetName(secondButton)}");

            Click(window, firstButton);
            WaitFor("first-target");
            Require(vm.ActiveInspectorFile is { FullPath: var currentFirst, LineRange: "L2", Column: 3 } && currentFirst == first &&
                vm.InspectorFileLines.Any(line => line.Number == 2 && line.IsTarget),
                "localhost file URI opens the exact known local path; inspector highlights only first line and retains column metadata");
            Click(window, secondButton);
            WaitFor("second-target");
            Require(vm.ActiveInspectorFile is { FullPath: var currentSecond, LineRange: "L2-L3" } && currentSecond == second &&
                vm.InspectorFileLines.Any(line => line.Number == 2 && line.IsTarget),
                "local range path preserves metadata and opens at its first line");

            Click(window, (Button)chips[foreign].Content!);
            Require(vm.ActiveInspectorFile?.FullPath == second && !vm.InspectorFileText.Contains("must not be loaded", StringComparison.Ordinal),
                "a referenced but unauthorized external-workspace file cannot open in the inspector");

            void WaitFor(string expected)
            {
                for (var i = 0; i < 60 && !vm.InspectorFileText.Contains(expected, StringComparison.Ordinal); i++) Pump(20);
                Require(vm.InspectorFileText.Contains(expected, StringComparison.Ordinal), $"local inspector reads {expected}");
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(workspace, []);
            store.Dispose();
            fixture.Delete(recursive: true);
        }
        Console.WriteLine("Native file links: duplicate labels, local authority, line/column/range, and scoped no-UNC opening.");
    }
}
