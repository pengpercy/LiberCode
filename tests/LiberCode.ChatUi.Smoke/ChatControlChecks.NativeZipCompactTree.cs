using System.IO.Compression;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeZipCompactTree()
    {
        // Frozen mobile-nitro zipTree.test.ts:14–35, genuine native preview.
        var fixture = Directory.CreateTempSubdirectory("libercode-native-zip-compact-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var root = fixture.CreateSubdirectory("workspace");
            var archive = Path.Combine(root.FullName, "tree.zip");
            var other = Path.Combine(root.FullName, "long.zip");
            var bytes = MakeZip(("a/b/c/readme.md", "readme text"), ("a/b/c/data.csv", "heading\ncsv entry"),
                ("top.txt", "top-level bytes"));
            var otherBytes = MakeZip(("a/b/c/d/member.txt", "other archive"));
            File.WriteAllBytes(archive, bytes);
            File.WriteAllBytes(other, otherBytes);
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "store.db"));
            store.WriteSetting("project.location:zip-compact", root.FullName);
            var owner = store.CreateThread("zip-compact", "Fixture", "Read ZIP", Selection);
            workspace = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var inspector = new RightPanelTabs { DataContext = workspace };
            var first = new InlineFileChip { File = new("tree.zip", archive, null, "", "DOC") };
            var second = new InlineFileChip { File = new("long.zip", other, null, "", "DOC") };
            window = new Window { Width = 810, Height = 680, DataContext = workspace,
                Content = new StackPanel { Children = { first, second, inspector } } };
            window.Show();
            Pump(110);

            Press((Button)first.Content!);
            var members = inspector.FindControl<ListBox>("InspectorArchiveMembers")!;
            var memberText = inspector.FindControl<SelectableTextBlock>("InspectorArchiveEntryText")!;
            Await(() => workspace.ActiveInspectorFile?.FullPath == archive, "the native file preview owns the actual local ZIP");
            Await(() => workspace.HasInspectorArchive && members.IsEffectivelyVisible && members.ItemCount > 0,
                "W1021 red: opening a real local ZIP must mount its native member tree.");
            var filter = inspector.FindControl<TextBox>("InspectorArchiveFilter");
            Require(filter is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }, "a mounted ZIP tree offers its own path filter");
            ExpectRows("a/b/c", "a/b/c/data.csv", "a/b/c/readme.md", "top.txt");
            var shortFolderTexts = MountedTexts(Member(0));
            Require(shortFolderTexts.Contains("2") &&
                string.Concat(shortFolderTexts.Where(text => text != "2")) == "a/b/c",
                "one mounted compact folder shows its full short caption and exact two-member count");

            Press(Member(0));
            ExpectRows("a/b/c", "top.txt");
            Require(filter!.Focus(), "the real ZIP path filter accepts focus");
            window.KeyTextInput("csv");
            Await(() => filter.Text == "csv", "typed query reaches the original archive filter");
            ExpectRows("a/b/c", "a/b/c/data.csv");
            Press(Member(1));
            Await(() => memberText.IsEffectivelyVisible && memberText.Text == "heading\ncsv entry" &&
                workspace.SelectedInspectorArchiveEntry?.Path == "a/b/c/data.csv",
                "the exact filtered member opens the existing preview on its own raw archive entry");
            Press(inspector.FindControl<Button>("InspectorArchiveBack")!);
            ExpectRows("a/b/c", "a/b/c/data.csv");
            Require(filter.Focus(), "filter still belongs to the same ZIP after returning from the preview");
            filter.SelectAll();
            window.KeyTextInput(" ");
            ExpectRows("a/b/c", "top.txt");

            Press((Button)second.Content!);
            Await(() => workspace.ActiveInspectorFile?.FullPath == other && filter.Text == "",
                "choosing another exact archive resets the former query and collapsed owner");
            ExpectRows("a/b/c/d", "a/b/c/d/member.txt");
            var longCaption = MountedTexts(Member(0));
            Require(longCaption.Contains("a/…/c/") && longCaption.Contains("d"),
                "the compact long path renders the exact abbreviated prefix and independent leaf name");
            Require(File.ReadAllBytes(archive).AsSpan().SequenceEqual(bytes) &&
                File.ReadAllBytes(other).AsSpan().SequenceEqual(otherBytes) &&
                Directory.EnumerateFileSystemEntries(root.FullName).ToHashSet().SetEquals([archive, other]) &&
                workspace.ActiveThread?.ThreadId == owner.ThreadId && store.GetThread(owner.ThreadId)!.Turns.Count == 0,
                "native ZIP filtering and preview never extract, modify, or replace either archive");

            void ExpectRows(params string[] paths)
            {
                Await(() => members.ItemCount == paths.Length &&
                    Enumerable.Range(0, paths.Length).All(i => MountedMember(members.Items[i]) is { } button &&
                        AutomationProperties.GetAutomationId(button) == $"InspectorArchiveRow:{paths[i]}"),
                    "native archive rows render in exact order: " + string.Join(", ", paths));
            }

            Button Member(int index) => MountedMember(members.Items[index])!;
            Button? MountedMember(object? item) => members.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("archive-member-open") && ReferenceEquals(button.DataContext, item));

            static string?[] MountedTexts(Button button) => button.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.IsEffectivelyVisible && !text.Classes.Contains("archive-disclosure"))
                .Select(text => text.Text).ToArray();

            void Press(Button button)
            {
                Await(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    window.InputHitTest(Center(button, window)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)),
                    "the real archive button owns its native hit point");
                Click(window, button);
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            fixture.Delete(recursive: true);
        }

        static byte[] MakeZip(params (string Name, string Text)[] files)
        {
            using var memory = new MemoryStream();
            using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, text) in files)
                {
                    using var member = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                    member.Write(Encoding.UTF8.GetBytes(text));
                }
            }
            return memory.ToArray();
        }

        static void Await(Func<bool> condition, string reason)
        {
            for (var tick = 0; tick < 150 && !condition(); tick++) Pump(20);
            Require(condition(), reason);
        }
    }
}
