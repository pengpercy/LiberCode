using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeReadOnlyCitationCenter()
    {
        var root = Directory.CreateTempSubdirectory("libercode-native-readonly-citation-");
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            const string project = "native-citation-center";
            const int line = 82;
            var checkout = root.CreateSubdirectory("checkout").FullName;
            var allowed = root.CreateSubdirectory("authorized-readonly").FullName;
            var foreign = root.CreateSubdirectory("unlisted").FullName;
            var file = Path.Combine(allowed, "notes.txt");
            var denied = Path.Combine(foreign, "notes.txt");
            var contents = Enumerable.Range(1, 140).Select(n =>
                $"line {n:D3} " + string.Concat(Enumerable.Repeat("variable length wrapped witness ", n % 7 + 1))).ToArray();
            File.WriteAllLines(file, contents);
            File.WriteAllText(denied, "Not an authorized linked folder.");
            var before = File.ReadAllBytes(file);
            using var db = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "test.db"));
            db.WriteSetting("project.location:" + project, checkout);
            db.WriteSetting(ProjectConfiguration.SettingKey(project), new ProjectConfiguration
                { Folders = [new TrackedProjectFolder(allowed, "Read-only source")] }.Serialize());
            var owner = db.CreateThread(project, "Local project", "Readonly citation center", Selection);
            var workspace = vm = new MainWindowViewModel(db);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace.Settings, null);
            workspace.ActiveThread = null;
            workspace.ActiveThread = workspace.Threads.Single(item => item.ThreadId == owner.ThreadId);
            var panel = new RightPanelTabs { DataContext = workspace };
            var baseChip = Chip(file, null);
            var linkedChip = Chip(file, "L" + line);
            var badChip = Chip(denied, "L1");
            var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
            var chips = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
            chips.Children.Add(baseChip);
            chips.Children.Add(linkedChip);
            chips.Children.Add(badChip);
            layout.Children.Add(chips);
            Grid.SetRow(panel, 1);
            layout.Children.Add(panel);
            window = new Window { DataContext = workspace, Content = layout, Width = 515, Height = 600 };
            window.Show();
            Pump(145);
            Click(window, (Button)baseChip.Content!);
            Await(() => workspace.ActiveInspectorFile?.FullPath == file && workspace.InspectorFileLines.Count >= 140 && !workspace.CanEditInspectorText,
                "the normal native chip opens the linked source as genuinely read-only");
            var viewport = panel.FindControl<ScrollViewer>("InspectorFileViewport")!;
            var lines = panel.FindControl<ItemsControl>("FileLines")!;
            Await(() => viewport.Extent.Height > 3000 && lines.ContainerFromIndex(0) is Control first &&
                lines.ContainerFromIndex(5) is Control wrapped && wrapped.Bounds.Height > first.Bounds.Height + 5,
                "the actual native preview measures multiple distinct wrapped row heights");
            viewport.Offset = new Vector(0, 120);
            Await(() => viewport.Offset.Y > 50, "the actual readonly source panel can be scrolled away from its original offset");
            Click(window, (Button)linkedChip.Content!);
            Await(Centered, "the real link centers the wrapped read-only source line in its native viewport");

            layout.Children.Remove(panel);
            panel.DataContext = null;
            panel = new RightPanelTabs { DataContext = workspace };
            Grid.SetRow(panel, 1);
            layout.Children.Add(panel);
            Await(Centered, "rebuilding the native source view centers the same owned citation again");
            Click(window, (Button)badChip.Content!);
            Require(workspace.ActiveInspectorFile?.FullPath == file && File.ReadAllBytes(file).SequenceEqual(before) &&
                db.GetThread(owner.ThreadId)!.Turns.Count == 0 && !workspace.CanEditInspectorText,
                "only the authorized linked source is opened and its bytes stay unchanged");

            bool Centered()
            {
                var fileLines = workspace.InspectorFileLines;
                if (fileLines.Count < line || fileLines[line - 1] is not { Number: line, IsTarget: true } exact) return false;
                var current = panel.FindControl<ItemsControl>("FileLines")!;
                if (current.ContainerFromIndex(line - 1) is not Control row || row.DataContext is not InspectorFileLine projected || projected != exact ||
                    current.GetVisualAncestors().OfType<ScrollContentPresenter>().FirstOrDefault() is not { } presenter ||
                    row.TranslatePoint(new Point(0, row.Bounds.Height / 2), presenter) is not { } point ||
                    presenter.Bounds.Height <= 100 || row.Bounds.Height <= 20) return false;
                return Math.Abs(point.Y - presenter.Bounds.Height / 2) < 2;
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm, null);
            root.Delete(recursive: true);
        }

        static InlineFileChip Chip(string file, string? location) => new()
        {
            File = new InlineFileReference(Path.GetFileName(file), file, location, "", "TXT")
        };

        static void Await(Func<bool> ready, string reason)
        {
            for (var attempt = 0; attempt < 260 && !ready(); attempt++) Pump(20);
            Require(ready(), reason);
        }
    }
}
