using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorHostFileLocation()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-native-host-file-location-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-host-file-location";
        const string draft = "Keep my unsent draft.";
        const string body = "# exact external source\n";
        try
        {
            var checkout = fixture.CreateSubdirectory("workspace");
            var external = fixture.CreateSubdirectory("t3-cleanup");
            var linked = Path.Combine(external.FullName, "report.md");
            var untracked = Path.Combine(fixture.CreateSubdirectory("t3-cleanup-untracked").FullName, "report.md");
            File.WriteAllText(linked, body);
            File.WriteAllText(untracked, "not the tracked report");
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "store.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, checkout.FullName);
            store.WriteSetting(ProjectConfiguration.SettingKey(project), new ProjectConfiguration
            {
                Folders = [new TrackedProjectFolder(external.FullName, "Tracked external folder")]
            }.Serialize());
            var owner = store.CreateThread(project, "Fixture", "External report", Selection);
            var peer = store.CreateThread(project, "Fixture", "Other owner", Selection);
            store.WriteComposerDraft(owner.ThreadId, draft);
            workspace = new MainWindowViewModel(store) { ActiveThread = owner, IsRightPanelOpen = true };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var panel = new RightPanelTabs { DataContext = workspace };
            var chip = new InlineFileChip { File = new("report.md", linked, null, "", "") };
            var outsideChip = new InlineFileChip { File = new("Not tracked report", untracked, null, "", "") };
            var chips = new StackPanel { Spacing = 7, Orientation = Avalonia.Layout.Orientation.Horizontal, Children = { chip, outsideChip } };
            var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { chips, panel } };
            Grid.SetRow(panel, 1);
            window = new Window { Width = 900, Height = 690, DataContext = workspace, Content = grid };
            window.Show();
            workspace.SelectInspectorTabCommand.Execute("Files");
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            Await(() => chip.Content is Button { IsEffectivelyVisible: true }, "the exact tracked file citation mounts");
            Click(window, (Button)chip.Content!);
            Await(() => workspace.IsFileViewerVisible && title.IsEffectivelyVisible && workspace.ActiveInspectorFile?.FullPath == linked &&
                title.Text == "report.md" && workspace.InspectorFileText.Contains("exact external source", StringComparison.Ordinal),
                "an existing mounted chip opens the already authorized external report");
            Click(window, (Button)outsideChip.Content!);
            Pump(150);
            Require(workspace.ActiveInspectorFile?.FullPath == linked &&
                !workspace.InspectorFileText.Contains("not the tracked report", StringComparison.Ordinal),
                "a similarly named file outside configured roots still cannot replace the authorized report");
            Point? point = null;
            for (var x = 2; x < Math.Min(40, title.Bounds.Width); x += 2)
            {
                if (title.TranslatePoint(new Point(x, title.Bounds.Height / 2), window) is not { } hit ||
                    !ReferenceEquals(window.InputHitTest(hit), title)) continue;
                point = hit;
                break;
            }
            Require(point is not null, "the mounted title has a real context hit target");
            window.MouseMove(point!.Value);
            window.MouseDown(point.Value, MouseButton.Right);
            window.MouseUp(point.Value, MouseButton.Right);
            Await(() => title.ContextMenu?.IsOpen == true, "the real native title context menu opens");
            var menu = title.ContextMenu!;
            Require(menu.Items.OfType<MenuItem>().SingleOrDefault(i => i.Name == "RevealActiveInspectorFileInTree") is
                null or { IsEffectivelyVisible: false } or { IsEffectivelyEnabled: false },
                "an existing route does not reveal the external file in the checkout tree");
            Console.WriteLine("Native file location preflight: mounted tracked external report, rejected untracked peer, real title popup.");
            var location = menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "InspectorHostFileLocation");
            Require(location is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                "the mounted external report title menu offers its read-only host path chain");
            var host = TopLevel.GetTopLevel(location!)!;
            Require(location!.Focus(), "the file location menu receives actual keyboard focus");
            host.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            host.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            Await(() => location.IsSubMenuOpen && location.Items.OfType<MenuItem>().All(item => item.IsEffectivelyVisible && item.IsAttachedToVisualTree()), "the passive submenu renders");
            var rows = location.Items.OfType<MenuItem>().ToArray();
            var labels = linked.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            Require(rows.Select(r => r.Header as string).SequenceEqual(labels) && rows.All(r => !r.IsEnabled) &&
                rows[^2].Header as string == "t3-cleanup" && rows[^1].Header as string == "report.md" &&
                workspace.ActiveInspectorFile?.FullPath == linked,
                "the real passive rows display exact ancestors in filesystem order and cannot navigate");
            workspace.ActiveThread = peer;
            Await(() => !menu.IsOpen && location.Items.Count == 0, "owner change retires the menu and clears old path fragments");
            Require(File.ReadAllText(linked) == body && File.ReadAllText(untracked) == "not the tracked report" &&
                store.ReadComposerDraft(owner.ThreadId) == draft && store.GetThread(owner.ThreadId)!.Turns.Count == 0 &&
                store.GetThread(peer.ThreadId)!.Turns.Count == 0,
                "passive location inspects neither a new file nor drafts and sends no turns");
            Console.WriteLine("Native file location accepted: existing external root, exact passive chain and stale owner retirement.");
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            fixture.Delete(recursive: true);
        }

        static void Await(Func<bool> condition, string reason)
        {
            for (var i = 0; i < 150 && !condition(); i++) Pump(20);
            Require(condition(), reason);
        }
    }
}
