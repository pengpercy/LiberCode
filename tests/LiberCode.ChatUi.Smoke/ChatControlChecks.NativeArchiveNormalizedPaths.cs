using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.TestFixtures;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;
internal static partial class ChatControlChecks
{
    internal static void NativeArchiveNormalizedPaths()
    {
        // Frozen T3 AttachmentFilePreview.browser.test.tsx:92, native bounded TAR.
        var fixture = Directory.CreateTempSubdirectory("libercode-native-archive-folders-");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        try
        {
            var checkout = fixture.CreateSubdirectory("workspace").FullName;
            var path = Path.Combine(checkout, "paths.tar");
            var bytes = LocalTarFixture.NormalizedPaths();
            File.WriteAllBytes(path, bytes);
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "store.db"));
            store.WriteSetting("project.location:archive-paths", checkout);
            var owner = store.CreateThread("archive-paths", "Fixture", "Read the local TAR", Selection);
            workspace = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var inspector = new RightPanelTabs { DataContext = workspace };
            var chip = new InlineFileChip { File = new("paths.tar", path, null, "", "DOC") };
            window = new Window { Width = 810, Height = 640, DataContext = workspace,
                Content = new StackPanel { Children = { chip, inspector } } };
            window.Show();
            Pump(110);
            Click(window, (Button)chip.Content!);
            var members = inspector.FindControl<ListBox>("InspectorArchiveMembers")!;
            var preview = inspector.FindControl<SelectableTextBlock>("InspectorArchiveEntryText")!;
            Await(() => workspace.ActiveInspectorFile?.FullPath == path && workspace.HasInspectorArchive &&
                members.IsEffectivelyVisible && members.ItemCount > 0, "actual native Files opens the bounded TAR snapshot");
            Require(Labels().SequenceEqual(["a"]),
                "the native archive root groups equivalent directory spellings into a single named folder");
            Await(() => MountedLabels().SequenceEqual(["a"]),
                "the real native archive folder button renders its normalized text and accessible name");
            Click(window, Member(0));
            Await(() => Labels().SequenceEqual(["dot.txt", "hello.txt", "hello.txt"]),
                "actual archive folder projects normalized sortable captions without losing duplicate entries");
            Await(() => MountedLabels().SequenceEqual(["dot.txt", "hello.txt", "hello.txt"]),
                "the mounted archive buttons display and expose both same-caption entries separately");
            var nestedHello = Member(1);
            var plainHello = Member(2);
            Require(!ReferenceEquals(nestedHello, plainHello) && !ReferenceEquals(nestedHello.DataContext, plainHello.DataContext),
                "the same visible and accessible caption belongs to two distinct native controls and member identities");
            SelectMember(1, "nested hello");
            SelectMember(2, "plain hello");
            SelectMember(0, "dot hello");
            var parent = inspector.FindControl<Button>("InspectorArchiveParent")!;
            Click(window, parent);
            Require(!parent.IsEnabled && Labels().SequenceEqual(["a"]) &&
                MountedLabels().SequenceEqual(["a"]) && File.ReadAllBytes(path).SequenceEqual(bytes) &&
                Directory.EnumerateFileSystemEntries(checkout).SequenceEqual([path]),
                "native Parent goes back to archive root without extracting, modifying or replacing the TAR or workspace");

            void SelectMember(int index, string expected)
            {
                Click(window!, Member(index));
                Await(() => preview.Text == expected, "a distinct same-caption raw archive member reads its own stored bytes: " + expected);
                var back = inspector.FindControl<Button>("InspectorArchiveBack")!;
                Click(window!, back);
                Require(string.IsNullOrEmpty(preview.Text) && Labels().SequenceEqual(["dot.txt", "hello.txt", "hello.txt"]) &&
                    MountedLabels().SequenceEqual(["dot.txt", "hello.txt", "hello.txt"]),
                    "native Back restores the same archive folder without choosing another raw entry");
            }

            Button Member(int index) => MountedMember(members.Items[index])!;
            Button? MountedMember(object? identity) => members.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("archive-member-open") &&
                ReferenceEquals(button.DataContext, identity));

            string?[] MountedLabels() => members.Items.Select(row =>
            {
                if (MountedMember(row) is not { } button) return null;
                var caption = button.GetVisualDescendants().OfType<TextBlock>()
                    .SingleOrDefault(text => text.IsEffectivelyVisible && Grid.GetColumn(text) == 0)?.Text;
                return caption == AutomationProperties.GetName(button) ? caption : null;
            }).ToArray();
            string?[] Labels() => members.Items.Select(row => (string?)row?.GetType().GetProperty("Path")?.GetValue(row)).ToArray();
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            fixture.Delete(recursive: true);
        }

        static void Await(Func<bool> condition, string reason)
        {
            for (var tick = 0; tick < 150 && !condition(); tick++) Pump(20);
            Require(condition(), reason);
        }
    }
}
