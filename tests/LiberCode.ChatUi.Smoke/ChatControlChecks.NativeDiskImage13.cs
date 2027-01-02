using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen diskImage.test.ts:13: exact synthetic image, ordinary file/dir only.
    // This never mounts, extracts, executes or resolves a member as an OS path.
    internal static void NativeDiskImage13()
    {
        const string expectedSha = "0095c02d6a08bdf179814bb7d77b7e3fa83283e207655507a42b3450544f7c04";
        const string demoPath = "Demo.app/Contents/MacOS/Demo";
        const string demoText = "#!/bin/sh\necho demo\n"; // inert frozen expected text
        const string readmePath = ".background/readme.txt";
        const string projectId = "native-dmg13-fixture";
        const string controlText = "ordinary TAR control\n";
        var bytes = Convert.FromBase64String(FrozenNativeDiskImage13Base64);
        Require(bytes.Length == 19985 && Digest(bytes) == expectedSha &&
            PreviewFileFormat.LiteralKind("demo.dmg") == PreviewFileKind.Archive,
            "exact frozen 19,985-byte synthetic DMG and existing archive kind");
        var expectedRows = new (string Path, bool Directory)[]
        {
            (".background", true), (readmePath, false),
            ("Demo.app", true), ("Demo.app/Contents", true),
            ("Demo.app/Contents/Info.plist", false), ("Demo.app/Contents/MacOS", true),
            (demoPath, false)
        };
        var tar = ControlTar();
        var parsedControl = LocalArchivePreview.Open("control.tar", tar);
        Require(parsedControl.Entries.Select(e => (e.Path, e.Directory)).SequenceEqual(new[] { ("control.txt", false) }) &&
            parsedControl.ReadEntry("control.txt", out var tarData) == LocalArchiveEntryResult.Available &&
            tarData.Span.SequenceEqual(Encoding.UTF8.GetBytes(controlText)),
            "direct existing TAR reader returns exact ordinary bytes");
        LocalArchivePreview? parsed = null;
        string? directError = null;
        try { parsed = LocalArchivePreview.Open("demo.dmg", bytes); }
        catch (InvalidDataException ex) { directError = ex.Message; }
        Require(Digest(bytes) == expectedSha, "direct archive admission leaves exact frozen input unchanged");

        var fixture = Directory.CreateTempSubdirectory("libercode-native-dmg13-");
        MainWindowViewModel? vm = null;
        Window? window = null;
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "store.db"));
        try
        {
            var checkout = fixture.CreateSubdirectory("workspace").FullName;
            var dmgPath = Path.Combine(checkout, "demo.dmg");
            var tarPath = Path.Combine(checkout, "control.tar");
            File.WriteAllBytes(dmgPath, bytes);
            File.WriteAllBytes(tarPath, tar);
            store.WriteSetting("project.location:" + projectId, checkout);
            store.WriteSetting(ProjectIconAppearance.SettingKey(projectId), ProjectIconAppearance.FromProjectName("Fixture").Serialize());
            var owner = store.CreateThread(projectId, "Fixture", "Read frozen disk image", Selection);
            vm = new MainWindowViewModel(store) { ActiveThread = owner };
            vm.Settings.StopProviderBackgroundRefresh();
            var inspector = new RightPanelTabs { DataContext = vm };
            var dmgChip = Chip(dmgPath);
            var tarChip = Chip(tarPath);
            var links = new StackPanel { Children = { tarChip, dmgChip } };
            var host = new Grid { ColumnDefinitions = new("180,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 780, DataContext = vm, Content = host };
            window.Show();
            window.Activate();
            Pump(160);
            var members = inspector.FindControl<ListBox>("InspectorArchiveMembers")!;
            var preview = inspector.FindControl<SelectableTextBlock>("InspectorArchiveEntryText")!;
            var parent = inspector.FindControl<Button>("InspectorArchiveParent")!;
            var back = inspector.FindControl<Button>("InspectorArchiveBack")!;
            Require(vm.ActiveThread?.ThreadId == owner.ThreadId && vm.Projects.Single(project => project.Id == projectId).Location == checkout &&
                vm.Projects.Single(project => project.Id == projectId).HasCustomIcon && SourceUnchanged(), "same synthetic selected project and exact regular source files");

            Click(window, (Button)tarChip.Content!);
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == tarPath && vm.HasInspectorArchive &&
                members.IsEffectivelyVisible && HasRows("control.txt"),
                "existing native mounted TAR can be admitted through selected verified regular-file route");
            OpenMember("control.txt");
            WaitFor(() => preview.IsEffectivelyVisible && preview.Text == controlText &&
                vm.InspectorArchiveEntryText == controlText, "existing physical TAR member selection displays ordinary literal");
            Require(!vm.CanStartInspectorTextEdit && SourceUnchanged(), "TAR control is read-only, source unchanged");
            Console.WriteLine("Native disk image :13 preflight: frozen size/SHA and archive kind exact; existing direct and mounted TAR control reads exact text; synthetic same-owner source unchanged.");

            Click(window, (Button)dmgChip.Content!);
            var binaryFallback = UiText.T("此文件包含二进制数据，无法以文本显示。");
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == dmgPath &&
                ((vm.HasInspectorArchive && members.IsEffectivelyVisible) ||
                 (!vm.HasInspectorArchive && !members.IsEffectivelyVisible && vm.InspectorFileText == binaryFallback)),
                "exact selected DMG reaches a settled native archive or binary text fallback");
            Require(SourceUnchanged() && vm.ActiveThread?.ThreadId == owner.ThreadId &&
                !vm.CanStartInspectorTextEdit && string.IsNullOrEmpty(preview.Text),
                "same selected verified DMG owner, no stale TAR member text and no editing");
            if (parsed is null && directError == "Unsupported or damaged local archive." &&
                !vm.HasInspectorArchive && vm.InspectorFileText == binaryFallback && !members.IsEffectivelyVisible)
                Console.WriteLine("Native disk image :13 old outcome: exact direct DMG rejected as unsupported/damaged; selected mounted DMG reached binary text fallback, archive hidden; source and owner unchanged.");
            Require(parsed is not null && directError is null && vm.HasInspectorArchive && members.IsEffectivelyVisible,
                "native disk image :13 semantic red: exact frozen selected DMG should open the existing bounded read-only archive, not binary fallback");

            Require(parsed!.Entries.Count == 7 && parsed.Entries.OrderBy(e => e.Path, StringComparer.Ordinal)
                .Select(e => (e.Path, e.Directory)).SequenceEqual(expectedRows),
                "direct archive exposes exactly seven ordinary frozen entries, excluding symlink");
            Require(vm.InspectorArchive!.Entries.OrderBy(e => e.Path, StringComparer.Ordinal)
                .Select(e => (e.Path, e.Directory)).SequenceEqual(expectedRows),
                "actual selected archive has the same exact seven ordinary frozen entries");
            Require(parsed.ReadEntry(demoPath, out var data) == LocalArchiveEntryResult.Available &&
                data.Span.SequenceEqual(Encoding.UTF8.GetBytes(demoText)),
                "direct selected ordinary Demo member matches frozen inert text bytes");
            Require(parsed.ReadEntry(readmePath, out var readme) == LocalArchiveEntryResult.Available && !readme.IsEmpty,
                "ordinary frozen readme bytes are available through existing archive-only API");
            var readmeText = new UTF8Encoding(false, true).GetString(readme.Span);
            Require(parsed.ReadEntry("Applications", out var unavailable) == LocalArchiveEntryResult.Unavailable && unavailable.IsEmpty &&
                parsed.ReadEntry("/Applications", out unavailable) == LocalArchiveEntryResult.Unavailable && unavailable.IsEmpty,
                "symlink and its literal target are unavailable archive labels, never resolved as OS paths");
            Require(parsed.ReadEntry("Demo.app", out unavailable) == LocalArchiveEntryResult.Unavailable && unavailable.IsEmpty,
                "directory contents remain unavailable as member bytes");
            Console.WriteLine("Native disk image :13 direct: exact seven ordinary paths/types, frozen Demo inert bytes, readme available, symlink/target and directory bytes unavailable.");

            AwaitRows(".background", "Demo.app");
            Require(!parent.IsEnabled, "actual archive root cannot navigate above root");
            OpenMember(".background");
            AwaitRows("readme.txt");
            OpenMember("readme.txt");
            WaitFor(() => preview.IsEffectivelyVisible && preview.Text == readmeText &&
                vm.InspectorArchiveEntryText == readmeText, "native ordinary readme shows its exact decoded snapshot bytes");
            Click(window, back);
            AwaitRows("readme.txt");
            WaitFor(() => string.IsNullOrEmpty(preview.Text), "back retires readme text");
            Click(window, parent);
            AwaitRows(".background", "Demo.app");
            OpenMember("Demo.app");
            AwaitRows("Contents");
            OpenMember("Contents");
            AwaitRows("MacOS", "Info.plist");
            OpenMember("MacOS");
            AwaitRows("Demo");
            OpenMember("Demo");
            WaitFor(() => preview.IsEffectivelyVisible && preview.Text == demoText &&
                vm.InspectorArchiveEntryText == demoText && vm.SelectedInspectorArchiveEntry?.Path == demoPath,
                "physical nested folder/member clicks reveal exact literal Demo text, not an executable action");
            Require(!vm.HasInspectorArchiveEntryImage && !vm.CanStartInspectorTextEdit && SourceUnchanged(),
                "ordinary member is read-only text and no file is extracted");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native archive clipboard.");
            clipboard.SetTextAsync("unchanged native archive clipboard").GetAwaiter().GetResult();
            Require(preview.Focus(), "native selectable archive member text owns focus");
            window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            Pump(35);
            Require(preview.SelectedText == demoText, "native select-all selects only inert member text");
            window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == demoText,
                "physical native copy writes exact inert member text to the isolated clipboard");
            Console.WriteLine("Native disk image :13 mounted: root and nested ordinary labels, readme and exact Demo literal text, physical copy; no symlink row or OS extraction.");

            Click(window, back);
            AwaitRows("Demo");
            WaitFor(() => string.IsNullOrEmpty(preview.Text), "back retires Demo text");
            Click(window, (Button)tarChip.Content!);
            WaitFor(() => vm.ActiveInspectorFile?.FullPath == tarPath && vm.HasInspectorArchive &&
                members.IsEffectivelyVisible && HasRows("control.txt") && string.IsNullOrEmpty(preview.Text),
                "switching to existing TAR retires old DMG member and navigation");
            OpenMember("control.txt");
            WaitFor(() => preview.Text == controlText, "existing TAR control remains readable after DMG");
            Require(SourceUnchanged() && vm.ActiveThread?.ThreadId == owner.ThreadId,
                "source bytes, checkout entries and selected owner unchanged throughout");
            Reject(bytes[..^1], "truncated");
            var nonFooter = (byte[])bytes.Clone();
            nonFooter.AsSpan(nonFooter.Length - 512, 4).Clear();
            Reject(nonFooter, "missing footer signature");
            Require(Digest(bytes) == expectedSha, "malformed direct clones leave frozen input unchanged");
            Console.WriteLine("Native disk image :13 accepted: existing TAR after switching, exact original bytes and directory entries retained; malformed footer controls refuse.");

            bool SourceUnchanged() => File.ReadAllBytes(dmgPath).AsSpan().SequenceEqual(bytes) &&
                File.ReadAllBytes(tarPath).AsSpan().SequenceEqual(tar) &&
                Directory.EnumerateFileSystemEntries(checkout).Order(StringComparer.Ordinal)
                    .SequenceEqual(new[] { tarPath, dmgPath }.Order(StringComparer.Ordinal));

            Button? Mounted(object? identity) => members.GetVisualDescendants().OfType<Button>().SingleOrDefault(b =>
                b.IsEffectivelyVisible && b.IsEffectivelyEnabled && b.Classes.Contains("archive-member-open") &&
                ReferenceEquals(b.DataContext, identity));

            bool HasRows(params string[] labels) => vm.InspectorArchiveRows.Select(r => r.Path).SequenceEqual(labels) &&
                members.Items.Cast<object>().SequenceEqual(vm.InspectorArchiveRows.Cast<object>()) &&
                vm.InspectorArchiveRows.All(row => Mounted(row) is { } button &&
                    AutomationProperties.GetName(button) == row.Path &&
                    button.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == row.Caption));

            void AwaitRows(params string[] labels) => WaitFor(() => HasRows(labels),
                "actual mounted archive labels: " + string.Join("|", labels));

            void OpenMember(string label)
            {
                var row = vm.InspectorArchiveRows.Single(r => r.Path == label);
                var button = Mounted(row) ?? throw new InvalidOperationException("Expected mounted archive member.");
                var point = Center(button, window);
                var hit = window.InputHitTest(point) as Visual;
                Require(hit is not null && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "actual physical archive member hit belongs to exact row: " + label);
                Click(window, button);
            }
        }
        finally
        {
            window?.Close();
            vm?.CloseOrchestration();
            fixture.Delete(recursive: true);
        }

        static string Digest(byte[] input) => Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
        static InlineFileChip Chip(string path) => new() { File = new(Path.GetFileName(path), path, null, "", "DOC") };
        static void Reject(byte[] input, string label)
        {
            var before = Digest(input);
            var rejected = false;
            try { _ = LocalArchivePreview.Open("demo.dmg", input); }
            catch (InvalidDataException) { rejected = true; }
            Require(rejected && Digest(input) == before, "malformed DMG direct snapshot rejected without mutation: " + label);
        }
        byte[] ControlTar()
        {
            using var output = new MemoryStream();
            using (var writer = new TarWriter(output, TarEntryFormat.Ustar, leaveOpen: true))
            using (var contents = new MemoryStream(Encoding.UTF8.GetBytes(controlText), writable: false))
                writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "control.txt") { DataStream = contents });
            return output.ToArray();
        }
    }

    // Exact frozen fixture blob 38769a46728c13f91693daccdea63afae5bd38ea
    // (15a3ce8d...:apps/web/test/fixtures/disk-images/demo.dmg).
    private const string FrozenNativeDiskImage13Base64 = """
        eAHt0EEKQWEUBeCTBai3A0OlZGhMydwKyEvSm1AWYBe28GcP1qOUYgOUNzGzgO9Ozj11Rl8Ws3lSqlJlVE/vl/Oq8zje9pNTGb+G
        g2fTz/eu3fZpY51tDtml98kmy2xS/w40AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBA4G+BN3qzEZl4Ae3QgQAAAADDoPlTH+SFUGHAgAEDBgwYMGDAwMvAAAwAAAF4AXN181QIcAwKYWBg
        ZIhhYGBYMPfFByDF8IAPRIJEIUAJSu+Hij9LnHXoEqOGe1e27u9bYlqSB6DiDUB1IHzhsMVSIDUKBnkIAAAz3hLveAFjYBgFoyEw
        GgKjITAaAqMhMBoCoyEwGgKjITAaAiMlBDy0GVgaGBgZDA30DEB+fm5u+/S5+bo0CHtdKpBmAWI2BgYBIMV4GYgnAPFFoBYgBcQM
        DFJADFIDAhARCBuFXFnDU3VdZBknRBBkFgjDTcGpD6KeAMnoAFTQAFIkAsRMUBrEJw+gmvcJaAjIXPIByDyID0HmiAExZeaR75JR
        naMhgBICAOviEXsH9ecCT+CeJIfpmI7JmPe/et9bX60IECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA4NEJ1CK6
        Ot19KGq9WV/yisy1kdxk6qmKpbudWrqhi5wAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECLQFnpuO6ZiMNe0KOwQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIEHhCBWoRXfnSs2jkDa39
        vqh35/5g5nWlbiTihyx7Mi/pdHlJRy94AgQIECBAgAABAgQIECBwbwJrp2M6JmNNq/WtWpTv/NX3/uXxSozFeLwdQ7E9hmNb45lA
        xFPZon59x6WxZj7S6p0PBv7K/XxKsOv3mboF95blmfcbZ8tzhHrm8uyhPHm4/c5PZ309VmYUB2M0DsXxOBqnM7J34mQczh5TjX4R
        mzKmw81c4juc9eXU7LjK043b0vH+f641K6soysFI5no8k3fdG3viQGxNif1532NxNqM4kzpDaXQsa8YypjMZz+l4t1FXzo7G6oys
        r1woU39Tq6U2VlU3t/Xd47nXjmx/3npkToN5B8/mcT1Wxa44lX8nMoZDjYiOZQwnYyLPFc+SNna+b0vk0zJStYkTJ4+ffmv0VKPH
        3Term00y3tqPpf/duzykFmXm1mfNn+FUKUIzM2RderzRzGUs9lWRtTwaM7fj65k1Q1q2kWui3G99+9XdaZ5Uc2JmRvR1Hpnmteoj
        ZacdyV1nRFlDZa5Vs/e/xVT69s/qez8zvlyrPCNsxTGzlltjUcZoXY7R7sZcLavoZK6WieYYFduBBzBG5XlllUpEA5mriDrdeUuj
        RW+8mpEcyaiGm2tqIuOqx/nqMrFhXlT7q/rWzPngszxuj1ezT6PoOHOqBm8222W/Wnmi2rF/s83DLcpcGsj3+tdzBR2KffnuN7OG
        BudJLGYNzbzLlvEpT5armrn3LJ9Mg9Hd/iSaGY3182J4EKNRoiipjMb3Vdk4fvSbYlTeZapZPVuknCkrqjozEJ1ncWm1sd3qTp8c
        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
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAAB
        AgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQI
        ECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBAgAABAgQIECBA
        gAABAgQIECBAgMBTKtCKGMqPnkUnb+rtr4v2cO5PZN5QdVMRv2Q5knlZp8vLOnrBEyBAgAABAgQIECBAgACBexNYOxuzcT7W9Frf
        bEX9z9/8378iXovpOBkfxPbYFZOxs/NOIOKZbNG+vvvSdDcf7fXOFwN/536+Jdjz51zdonujeebTztl6j9DOXO8e6s3D7Xd+Luvb
        sSqjeDcOxeE4Hu/FmYzswzgVR7LHTKdfxJaM6Ug3V3xHsr5OzY+r3m7clo6v//dat7KJog6mMrfj+bzr/tgXb8eOlDiY9z0WH2UU
        51Jnexody5rpjOlcxnMmPu7U1dlD8WxGtq4ulGl9V6unNt1Ud7ftvSdzrx/Zwbz11IIGtxy8kMftWB174nT+ncgYDnciOpYxnIqz
        ea48K20efN+eyNc1Uq2zJ04dP/P+odOdHnffPNttkvG2fq3+d+/ykFrUzG3Pmz+TqVJCczNkQ3q81c01FgeayHoenZk78PPMmyE9
        28g1Uffb2P90d5onzZyYmxHrBo9M91rtqdrpR3LXGVFrqOZaM3v/X0zVd/28vvcz4+ta9Y6wF8fcWu6NRY3RhhyjvZ25WqvoVK6W
        s90xKtvxBzBG9b6ySRXReOYmokF33tZpMRavZyRHM6rJ7po6m3G14/PmMrHplqgONvW9mfPZN3ncH69un04xcOY0Dd7ptst+rXqj
        OrB/t83DLWoujed3/Zu5gg7Hgfz2m1tDE7dILGUNzX3L1vjUm+WmZuE968k0EcP9J9HcaGy8JYYHMRoVRaUajZ+bsnP86DdlVN8y
        zayeL1JnakU1Z8Zj8CyuVpv7re705KiWWzL31u9iz9xaM1vybvXsO5TP4JNZTuZ6Ob9gzWzNUbrD83hJa2ZV3rlSjdKVpuwcP/pN
        2W3N3IzFYjqPPk4RECBAgMATKvDF2MoTK/eteGnF2OjV0R9GL458NXJhZMPwjeE/hk8MvzF0Y+jHoZfbP7W+b22Ki/k/eP///yeU
        w8ciQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAg
        QIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgQIAAAQIECBAgcF8C/wEjlSEMPD94bWwgdmVyc2lv
        bj0iMS4wIiBlbmNvZGluZz0iVVRGLTgiPz4KPCFET0NUWVBFIHBsaXN0IFBVQkxJQyAiLS8vQXBwbGUvL0RURCBQTElTVCAxLjAv
        L0VOIiAiaHR0cDovL3d3dy5hcHBsZS5jb20vRFREcy9Qcm9wZXJ0eUxpc3QtMS4wLmR0ZCI+CjxwbGlzdCB2ZXJzaW9uPSIxLjAi
        Pgo8ZGljdD4KCTxrZXk+cmVzb3VyY2UtZm9yazwva2V5PgoJPGRpY3Q+CgkJPGtleT5ibGt4PC9rZXk+CgkJPGFycmF5PgoJCQk8
        ZGljdD4KCQkJCTxrZXk+QXR0cmlidXRlczwva2V5PgoJCQkJPHN0cmluZz4weDAwNTA8L3N0cmluZz4KCQkJCTxrZXk+Q0ZOYW1l
        PC9rZXk+CgkJCQk8c3RyaW5nPlByb3RlY3RpdmUgTWFzdGVyIEJvb3QgUmVjb3JkIChNQlIgOiAwKTwvc3RyaW5nPgoJCQkJPGtl
        eT5EYXRhPC9rZXk+CgkJCQk8ZGF0YT4KCQkJCWJXbHphQUFBQUFFQUFBQUFBQUFBQUFBQUFBQUFBQUFCQUFBQUFBQUFBQUFBCgkJ
        CQlBQWdJQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFJQUFBQWdyR3JkdEFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBCgkJCQlB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFDZ0FBQUJRQUFBQXNBQUFBQUFBQUFBQUFBQUFBQUFBQUJBQUFBCgkJCQlBQUFB
        Rm04QUFBQUFBQUFBSC8vLy8vOEFBQUFBQUFBQUFBQUFBQUVBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBPQoJ
        CQkJPC9kYXRhPgoJCQkJPGtleT5JRDwva2V5PgoJCQkJPHN0cmluZz4tMTwvc3RyaW5nPgoJCQkJPGtleT5OYW1lPC9rZXk+CgkJ
        CQk8c3RyaW5nPlByb3RlY3RpdmUgTWFzdGVyIEJvb3QgUmVjb3JkIChNQlIgOiAwKTwvc3RyaW5nPgoJCQk8L2RpY3Q+CgkJCTxk
        aWN0PgoJCQkJPGtleT5BdHRyaWJ1dGVzPC9rZXk+CgkJCQk8c3RyaW5nPjB4MDA1MDwvc3RyaW5nPgoJCQkJPGtleT5DRk5hbWU8
        L2tleT4KCQkJCTxzdHJpbmc+R1BUIEhlYWRlciAoUHJpbWFyeSBHUFQgSGVhZGVyIDogMSk8L3N0cmluZz4KCQkJCTxrZXk+RGF0
        YTwva2V5PgoJCQkJPGRhdGE+CgkJCQliV2x6YUFBQUFBRUFBQUFBQUFBQUFRQUFBQUFBQUFBQkFBQUFBQUFBQUFBQQoJCQkJQUFn
        SUFBQUFBUUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBSUFBQUFnRk5yMFlnQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBCgkJCQlBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBCgkJCQlBQUFBQUFBQ2dBQUFCUUFBQUFjQUFBQUFBQUFBQUFBQUFBQUFBQUFCQUFBQQoJCQkJQUFBQUZpSUFB
        QUFBQUFBQVRmLy8vLzhBQUFBQUFBQUFBQUFBQUFFQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQT0KCQkJCTwv
        ZGF0YT4KCQkJCTxrZXk+SUQ8L2tleT4KCQkJCTxzdHJpbmc+MDwvc3RyaW5nPgoJCQkJPGtleT5OYW1lPC9rZXk+CgkJCQk8c3Ry
        aW5nPkdQVCBIZWFkZXIgKFByaW1hcnkgR1BUIEhlYWRlciA6IDEpPC9zdHJpbmc+CgkJCTwvZGljdD4KCQkJPGRpY3Q+CgkJCQk8
        a2V5PkF0dHJpYnV0ZXM8L2tleT4KCQkJCTxzdHJpbmc+MHgwMDUwPC9zdHJpbmc+CgkJCQk8a2V5PkNGTmFtZTwva2V5PgoJCQkJ
        PHN0cmluZz5HUFQgUGFydGl0aW9uIERhdGEgKFByaW1hcnkgR1BUIFRhYmxlIDogMik8L3N0cmluZz4KCQkJCTxrZXk+RGF0YTwv
        a2V5PgoJCQkJPGRhdGE+CgkJCQliV2x6YUFBQUFBRUFBQUFBQUFBQUFnQUFBQUFBQUFBZ0FBQUFBQUFBQUFBQQoJCQkJQUFnSUFB
        QUFBZ0FBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBSUFBQUFncFRqRDBBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBCgkJCQlBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBCgkJCQlBQUFBQUFBQ2dBQUFCUUFBQUVFQUFBQUFBQUFBQUFBQUFBQUFBQUFnQUFBQQoJCQkJQUFBQUFBQUFBQUFB
        QUFBQXNQLy8vLzhBQUFBQUFBQUFBQUFBQUNBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQT0KCQkJCTwvZGF0
        YT4KCQkJCTxrZXk+SUQ8L2tleT4KCQkJCTxzdHJpbmc+MTwvc3RyaW5nPgoJCQkJPGtleT5OYW1lPC9rZXk+CgkJCQk8c3RyaW5n
        PkdQVCBQYXJ0aXRpb24gRGF0YSAoUHJpbWFyeSBHUFQgVGFibGUgOiAyKTwvc3RyaW5nPgoJCQk8L2RpY3Q+CgkJCTxkaWN0PgoJ
        CQkJPGtleT5BdHRyaWJ1dGVzPC9rZXk+CgkJCQk8c3RyaW5nPjB4MDA1MDwvc3RyaW5nPgoJCQkJPGtleT5DRk5hbWU8L2tleT4K
        CQkJCTxzdHJpbmc+IChBcHBsZV9GcmVlIDogMyk8L3N0cmluZz4KCQkJCTxrZXk+RGF0YTwva2V5PgoJCQkJPGRhdGE+CgkJCQli
        V2x6YUFBQUFBRUFBQUFBQUFBQUlnQUFBQUFBQUFBR0FBQUFBQUFBQUFBQQoJCQkJQUFnSUFBQUFBd0FBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBSUFBQUFnQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBCgkJCQlBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBCgkJCQlBQUFBQUFB
        Q0FBQUFBZ0FBQUVFQUFBQUFBQUFBQUFBQUFBQUFBQUFHQUFBQQoJCQkJQUFBQUFMQUFBQUFBQUFBQUFQLy8vLzhBQUFBQUFBQUFB
        QUFBQUFZQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQT0KCQkJCTwvZGF0YT4KCQkJCTxrZXk+SUQ8L2tleT4K
        CQkJCTxzdHJpbmc+Mjwvc3RyaW5nPgoJCQkJPGtleT5OYW1lPC9rZXk+CgkJCQk8c3RyaW5nPiAoQXBwbGVfRnJlZSA6IDMpPC9z
        dHJpbmc+CgkJCTwvZGljdD4KCQkJPGRpY3Q+CgkJCQk8a2V5PkF0dHJpYnV0ZXM8L2tleT4KCQkJCTxzdHJpbmc+MHgwMDUwPC9z
        dHJpbmc+CgkJCQk8a2V5PkNGTmFtZTwva2V5PgoJCQkJPHN0cmluZz5kaXNrIGltYWdlIChBcHBsZV9IRlMgOiA0KTwvc3RyaW5n
        PgoJCQkJPGtleT5EYXRhPC9rZXk+CgkJCQk8ZGF0YT4KCQkJCWJXbHphQUFBQUFFQUFBQUFBQUFBS0FBQUFBQUFBQTZZQUFBQUFB
        QUFBQUFBCgkJCQlBQWdJQUFBQUJBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFJQUFBQWdvb1lxeUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBCgkJCQlBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFJZ0FBQUJRQUFBRUVBQUFBQUFBQUFBQUFBQUFBQUFBZmFBQUFB
        CgkJCQlBQUFBR1FJQUFBQUFBQUFWaHdBQUFBQUFBQUFBQUFBQUFBQUFCOW9BQUFBQQoJCQkJQUFBQUpnQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBZ0FBQUFBQUFBQUJuQUFBQUFBQUFBQUFBQUFBQUFBQUFBQWdBQUFCUUFBCgkJ
        CQlBQThBQUFBQUFBQU9jQUFBQUFBQUFBQWdBQUFBQUFBQUZvNEFBQUFBQUFBQQoJCQkJNndBQUFBSUFBQUFQQUFBQUFBQUFEcEFB
        QUFBQUFBQUFCZ0FBQUFBQUFBQ3cKCQkJCUFBQUFBQUFBQUFDQUFBQUZBQUFBRHdBQUFBQUFBQTZXQUFBQUFBQUFBQUVBCgkJCQlB
        QUFBQUFBWGVRQUFBQUFBQUFDR0FBQUFBZ0FBQUE4QUFBQUFBQUFPbHdBQQoJCQkJQUFBQUFBQUJBQUFBQUFBQUYvOEFBQUFBQUFB
        QUFQLy8vLzhBQUFBQUFBQUEKCQkJCUFBQUFEcGdBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQT0KCQkJCTwvZGF0YT4K
        CQkJCTxrZXk+SUQ8L2tleT4KCQkJCTxzdHJpbmc+Mzwvc3RyaW5nPgoJCQkJPGtleT5OYW1lPC9rZXk+CgkJCQk8c3RyaW5nPmRp
        c2sgaW1hZ2UgKEFwcGxlX0hGUyA6IDQpPC9zdHJpbmc+CgkJCTwvZGljdD4KCQkJPGRpY3Q+CgkJCQk8a2V5PkF0dHJpYnV0ZXM8
        L2tleT4KCQkJCTxzdHJpbmc+MHgwMDUwPC9zdHJpbmc+CgkJCQk8a2V5PkNGTmFtZTwva2V5PgoJCQkJPHN0cmluZz5HUFQgUGFy
        dGl0aW9uIERhdGEgKEJhY2t1cCBHUFQgVGFibGUgOiA1KTwvc3RyaW5nPgoJCQkJPGtleT5EYXRhPC9rZXk+CgkJCQk8ZGF0YT4K
        CQkJCWJXbHphQUFBQUFFQUFBQUFBQUFPd0FBQUFBQUFBQUFnQUFBQUFBQUFBQUFBCgkJCQlBQWdJQUFBQUJRQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFJQUFBQWdwVGpEMEFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJ
        CUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBCgkJCQlBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFB
        QUFBQUFDZ0FBQUJRQUFBQThBQUFBQUFBQUFBQUFBQUFBQUFBQWdBQUFBCgkJCQlBQUFBR0I0QUFBQUFBQUFBc1AvLy8vOEFBQUFB
        QUFBQUFBQUFBQ0FBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBPQoJCQkJPC9kYXRhPgoJCQkJPGtleT5JRDwv
        a2V5PgoJCQkJPHN0cmluZz40PC9zdHJpbmc+CgkJCQk8a2V5Pk5hbWU8L2tleT4KCQkJCTxzdHJpbmc+R1BUIFBhcnRpdGlvbiBE
        YXRhIChCYWNrdXAgR1BUIFRhYmxlIDogNSk8L3N0cmluZz4KCQkJPC9kaWN0PgoJCQk8ZGljdD4KCQkJCTxrZXk+QXR0cmlidXRl
        czwva2V5PgoJCQkJPHN0cmluZz4weDAwNTA8L3N0cmluZz4KCQkJCTxrZXk+Q0ZOYW1lPC9rZXk+CgkJCQk8c3RyaW5nPkdQVCBI
        ZWFkZXIgKEJhY2t1cCBHUFQgSGVhZGVyIDogNik8L3N0cmluZz4KCQkJCTxrZXk+RGF0YTwva2V5PgoJCQkJPGRhdGE+CgkJCQli
        V2x6YUFBQUFBRUFBQUFBQUFBTzRBQUFBQUFBQUFBQkFBQUFBQUFBQUFBQQoJCQkJQUFnSUFBQUFCZ0FBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBSUFBQUFnUmJpN0JRQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBCgkJCQlBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBCgkJCQlBQUFBQUFB
        Q2dBQUFCUUFBQUE4QUFBQUFBQUFBQUFBQUFBQUFBQUFCQUFBQQoJCQkJQUFBQUFOUUFBQUFBQUFBQVQvLy8vLzhBQUFBQUFBQUFB
        QUFBQUFFQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQT0KCQkJCTwvZGF0YT4KCQkJCTxrZXk+SUQ8L2tleT4K
        CQkJCTxzdHJpbmc+NTwvc3RyaW5nPgoJCQkJPGtleT5OYW1lPC9rZXk+CgkJCQk8c3RyaW5nPkdQVCBIZWFkZXIgKEJhY2t1cCBH
        UFQgSGVhZGVyIDogNik8L3N0cmluZz4KCQkJPC9kaWN0PgoJCTwvYXJyYXk+CgkJPGtleT5wbHN0PC9rZXk+CgkJPGFycmF5PgoJ
        CQk8ZGljdD4KCQkJCTxrZXk+QXR0cmlidXRlczwva2V5PgoJCQkJPHN0cmluZz4weDAwNTA8L3N0cmluZz4KCQkJCTxrZXk+RGF0
        YTwva2V5PgoJCQkJPGRhdGE+CgkJCQlBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBCgkJCQlBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBCgkJCQlBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBCgkJCQlBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBCgkJCQlBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBCgkJCQlBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFFQUFRQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        CgkJCQlBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBCgkJ
        CQlBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBCgkJCQlB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBCgkJCQlBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFB
        QUFBQUFBQUFBQUFBQUEKCQkJCUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBCgkJCQlBQUFBQUFB
        QUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQUFBQQoJCQkJQUFBQUFBQUFBQUFBCgkJCQk8L2RhdGE+CgkJCQk8a2V5
        PklEPC9rZXk+CgkJCQk8c3RyaW5nPjA8L3N0cmluZz4KCQkJCTxrZXk+TmFtZTwva2V5PgoJCQkJPHN0cmluZz48L3N0cmluZz4K
        CQkJPC9kaWN0PgoJCTwvYXJyYXk+Cgk8L2RpY3Q+CjwvZGljdD4KPC9wbGlzdD4Ka29seQAAAAQAAAIAAAAAAQAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAuiQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAALokAAAAAAAAdiAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIAAAAguKWiSAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
        AAAAAAAAAAAAAAAAAAABAAAAAAAADuEAAAAAAAAAAAAAAAA=
        """;
}
