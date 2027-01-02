using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Native heading-only adjacent prerequisite for frozen FilePreviewPanel.browser.test.tsx:748.
    // That upstream case additionally refreshes a rendered revision; this probe never refreshes
    // or writes through the product, never creates a browser/iframe or reads beyond this fixture.
    internal static void NativeStaticHtmlHeading748()
    {
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "",
            "Linux isolated fixture explicitly prevents updates and outbound Git");
        const string source = "<h1>v1</h1>";
        const string table = "<table><tr><td>Research</td></tr></table>";
        const string control = table + "<ol start=\"5\" reversed=\"\" type=\"i\"><li value=\"4\">Step</li></ol>";
        const string projectId = "native-static-html-heading748-fixture";
        const string draft = "Preserve separate unsent draft";
        var sourceBytes = Encoding.UTF8.GetBytes(source);
        var controlBytes = Encoding.UTF8.GetBytes(control);
        Require(sourceBytes.Length == 11 && PreviewFileFormat.LiteralKind("page.html") == PreviewFileKind.Html,
            "exact frozen page.html and eleven-byte heading source");
        var existing = StaticHtmlDocument.Parse(control);
        Require(existing is not null && existing.Blocks.Count == 2 &&
            existing.Blocks[0] is StaticHtmlTable grid && grid.Rows.Count == 1 &&
            grid.Rows[0].SequenceEqual(new[] { "Research" }) &&
            existing.Blocks[1] is StaticHtmlOrderedList list && list.Items.SequenceEqual(new[] { "iv. Step" }),
            "existing static table and ordered list direct grammar unchanged");
        var refused = new[]
        {
            "<h1></h1>", "<h1> v1</h1>", "<h1>v1 </h1>",
            "<h1>\u00a0v1</h1>", "<h1>v1\u00a0</h1>", "<h1>\u2003v1</h1>", "<h1>\u00a0</h1>",
            "<h1 id=\"ordinary\">v1</h1>", "<h1 onclick=\"inert\">v1</h1>",
            "<h1><em>v1</em></h1>", "<h1>v1</h1><h1>v2</h1>",
            "<h1>v1&amp;v2</h1>", "<h1>v1<>v2</h1>", "<h1>v1>v2</h1>",
            "<h1>v1\u0000</h1>", "<h1>v1\u202e</h1>", "<h1>v1\ud800</h1>",
            "<h1>v1\u2028</h1>", "<h1>\ufffd</h1>", "<h1>" + new string('a', 513) + "</h1>",
            "<H1>v1</H1>", " <h1>v1</h1>", "<h1>v1</h1>\n", table + "<h1>v1</h1>",
            "<h1><a href=\"inert\">v1</a></h1>", "<h1><img src=\"inert\"></h1>"
        };
        Require(refused.Distinct(StringComparer.Ordinal).Count() == 26 &&
            refused.All(item => StaticHtmlDocument.Parse(item) is null),
            "26 separate unsupported heading variants remain source; no broad HTML grammar expansion");
        var parsedHeading = StaticHtmlDocument.Parse(source);

        var fixture = Directory.CreateTempSubdirectory("libercode-native-static-html-heading748-");
        MainWindowViewModel? vm = null;
        Window? window = null;
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "store.db"));
        try
        {
            var checkout = fixture.CreateSubdirectory("workspace").FullName;
            var pagePath = Path.Combine(checkout, "page.html");
            var controlPath = Path.Combine(checkout, "control.html");
            File.WriteAllBytes(pagePath, sourceBytes);
            File.WriteAllBytes(controlPath, controlBytes);
            var pageMtime = File.GetLastWriteTimeUtc(pagePath);
            var controlMtime = File.GetLastWriteTimeUtc(controlPath);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + projectId, checkout);
            store.WriteSetting(ProjectIconAppearance.SettingKey(projectId), ProjectIconAppearance.FromProjectName("Fixture").Serialize());
            var owner = store.CreateThread(projectId, "Fixture", "Read exact local heading", Selection);
            store.WriteComposerDraft(owner.ThreadId, draft);
            vm = new MainWindowViewModel(store) { ActiveThread = owner };
            vm.Settings.StopProviderBackgroundRefresh();
            Require(vm.Providers.Count == 0, "no configured provider can execute");
            var panel = new RightPanelTabs { DataContext = vm };
            var page = Chip(pagePath);
            var other = Chip(controlPath);
            var host = new Grid { ColumnDefinitions = new("180,*"), Children = { new StackPanel
                { Children = { other, page } }, panel } };
            Grid.SetColumn(panel, 1);
            window = new Window { Width = 1120, Height = 780, DataContext = vm, Content = host };
            window.Show();
            window.Activate();
            Pump(160);

            var preview = panel.FindControl<InspectorStaticHtml>("InspectorHtmlStaticPreview")!;
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            var tabs = panel.FindControl<ItemsControl>("InspectorOpenFileTabs")!;
            WaitFor(() => vm.ActiveThread?.ThreadId == owner.ThreadId && vm.ComposerContextId == owner.ThreadId &&
                vm.ComposerText == draft && vm.ActiveThread?.ProjectId == projectId && vm.Projects.Count(item => item.Id == projectId) == 1,
                "initial exact synthetic owner and unsent draft settle before capture");
            var activeOwner = vm.ActiveThread;
            var context = vm.ComposerContextId;
            var visit = vm.ComposerDraftVisit;
            var project = vm.Projects.Single(item => item.Id == projectId);
            var events = store.GetEvents(owner.ThreadId).ToArray();
            Require(activeOwner?.ThreadId == owner.ThreadId && context == owner.ThreadId &&
                vm.ActiveThread?.ProjectId == projectId && ReferenceEquals(vm.Projects.SingleOrDefault(item => item.Id == projectId), project) && project.Location == checkout && project.HasCustomIcon &&
                SourceUnchanged() && OwnerUnchanged(), "same exact synthetic selected project/owner/context and original local source files");

            var controlOwner = Open(other, controlPath, control);
            var controlSnapshot = vm.InspectorSelectableSource;
            WaitFor(MountedControl, "actual existing native static table and list mount exact captions");
            Require(vm.InspectorHtmlDocument is { } mountedControl &&
                mountedControl.Blocks.Count == 2 && ReferenceEquals(vm.ActiveInspectorFile, controlOwner) &&
                ReferenceEquals(vm.InspectorSelectableSource, controlSnapshot) && OwnsMountedTab(controlOwner) &&
                SourceUnchanged() && OwnerUnchanged(),
                "existing table and list not detached or replaced by heading parser");
            Console.WriteLine("Native static HTML heading :748 preflight: exact frozen 11-byte page, 26 direct refusals, existing direct and mounted table/list intact; synthetic owner, draft and files unchanged.");

            var pageOwner = Open(page, pagePath, source);
            var pageSnapshot = vm.InspectorSelectableSource;
            WaitFor(() => vm.InspectorHtmlDocument is not null
                ? MountedHeading() is not null
                : SourceLine(source), "actual selected heading settles into rendered heading or raw native source fallback");
            Require(SourceUnchanged() && OwnerUnchanged() &&
                ReferenceEquals(vm.ActiveInspectorFile, pageOwner) && OwnsMountedTab(pageOwner) &&
                ReferenceEquals(vm.InspectorSelectableSource, pageSnapshot) && pageSnapshot == source &&
                vm.InspectorFileText.Contains(source, StringComparison.Ordinal),
                "verified selected same-owner page retains exact literal source and no edits");
            if (parsedHeading is null && vm.InspectorHtmlDocument is null &&
                !preview.IsEffectivelyVisible && MountedHeading() is null && SourceLine(source))
                Console.WriteLine("Native static HTML heading :748 old outcome: exact selected page is raw native source only, no static HTML document or mounted heading; owner and files unchanged.");
            Require(parsedHeading is not null && vm.InspectorHtmlDocument is not null &&
                MountedHeading() is not null,
                "native static HTML heading :748 semantic red: exact frozen selected heading must mount a literal native H1, not source-only fallback");

            var heading = MountedHeading()!;
            var headingPeer = ControlAutomationPeer.CreatePeerForElement(heading);
            Require(heading.Text == "v1" && heading.FontSize == 18 && heading.FontWeight == FontWeight.SemiBold &&
                AutomationProperties.GetHeadingLevel(heading) == 1 && headingPeer is not null &&
                headingPeer.GetHeadingLevel() == 1 && headingPeer.GetName() == "v1" &&
                panel.GetVisualDescendants().OfType<TextBlock>().Any(caption => caption.IsEffectivelyVisible &&
                    caption.Text == UiText.T("静态 HTML 预览（保留原始源码）")) &&
                ReferenceEquals(preview.Document, vm.InspectorHtmlDocument) && preview.Document!.Blocks.Count == 1 &&
                parsedHeading!.Blocks.SequenceEqual(preview.Document.Blocks) &&
                ReferenceEquals(vm.ActiveInspectorFile, pageOwner) && ReferenceEquals(vm.InspectorSelectableSource, pageSnapshot) &&
                OwnsMountedTab(pageOwner) && OwnerUnchanged() &&
                !preview.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible),
                "single dedicated native passive literal heading with no interactive resource action");
            var reopenedControl = Open(other, controlPath, control);
            WaitFor(MountedControl, "existing native table and list remount after heading visit");
            Require(MountedHeading() is null && preview.Document?.Blocks.Count == 2 &&
                ReferenceEquals(reopenedControl, controlOwner) && ReferenceEquals(vm.ActiveInspectorFile, controlOwner) &&
                !ReferenceEquals(pageOwner, vm.ActiveInspectorFile) && OwnsMountedTab(controlOwner) &&
                vm.OpenFiles.Count == 2 && ReferenceEquals(vm.OpenFiles[0], controlOwner) &&
                ReferenceEquals(vm.OpenFiles[1], pageOwner) && OwnerUnchanged() && SourceUnchanged(),
                "old heading retires and exact existing selected-file regression unchanged");
            Console.WriteLine("Native static HTML heading :748 accepted: exact frozen v1 mounts passive native H1, existing table/list after switch, source and owner unchanged; heading-only prerequisite, no refresh claim.");

            InlineFileReference Open(InlineFileChip chip, string path, string expected)
            {
                var button = (Button)chip.Content!;
                var hit = window.InputHitTest(Center(button, window)) as Visual;
                Require(hit is not null && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                    "physical chip hit belongs to exact local fixture selection");
                Click(window, button);
                WaitFor(() => vm.IsFilesTab && vm.IsFileViewerVisible &&
                    vm.ActiveInspectorFile is { } selected && selected.FullPath == path &&
                    vm.InspectorSelectableSource == expected && OwnsMountedTab(selected) &&
                    title.IsEffectivelyVisible && title.Text == Path.GetFileName(path),
                    "actual mounted chip selects exact verified local file snapshot and physical file tab");
                return vm.ActiveInspectorFile!;
            }

            bool OwnsMountedTab(InlineFileReference file) => vm.OpenFiles.Count(open => ReferenceEquals(open, file)) == 1 &&
                vm.InspectorOpenFileTabs.SingleOrDefault(tab => ReferenceEquals(tab.File, file)) is { IsSelected: true } selected &&
                tabs.IsEffectivelyVisible && tabs.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("inspector-file-tab") &&
                    button.Classes.Contains("selected") && ReferenceEquals(button.DataContext, selected) &&
                    ReferenceEquals(button.Tag, file) && AutomationProperties.GetName(button) == selected.AccessibleName);

            bool MountedControl() => preview.IsEffectivelyVisible && preview.Document is not null &&
                preview.GetVisualDescendants().OfType<Grid>().Any(g => g.IsEffectivelyVisible &&
                    g.Classes.Contains("static-html-table") && g.Children.OfType<Border>().Any(b =>
                        b.Classes.Contains("static-html-cell") && b.Child is TextBlock { Text: "Research" } cell &&
                        cell.IsEffectivelyVisible && cell.Bounds.Height > 0)) &&
                preview.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible &&
                    t.Bounds.Height > 0 && t.Text == "iv. Step");
            TextBlock? MountedHeading() => preview.IsEffectivelyVisible
                ? preview.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(t =>
                    t.IsEffectivelyVisible && t.Bounds.Height > 0 && t.Classes.Contains("static-html-heading") && t.Text == "v1")
                : null;
            bool SourceLine(string value) => panel.GetVisualDescendants().OfType<FindTextBlock>().Any(line =>
                line.IsEffectivelyVisible && line.IsSourceLine && line.Bounds.Height > 0 && line.Text == value);
            bool OwnerUnchanged() => ReferenceEquals(vm.ActiveThread, activeOwner) &&
                vm.ActiveThread?.ProjectId == projectId && ReferenceEquals(vm.Projects.SingleOrDefault(item => item.Id == projectId), project) && vm.ComposerContextId == context && vm.ComposerDraftVisit == visit &&
                !vm.IsInspectorTextEditing && vm.ComposerText == draft && store.ReadComposerDraft(owner.ThreadId) == draft &&
                store.GetThread(owner.ThreadId)!.Turns.Count == 0 && store.GetEvents(owner.ThreadId).SequenceEqual(events) &&
                store.ReadComposerQueue().Count == 0;
            bool SourceUnchanged() => File.ReadAllBytes(pagePath).AsSpan().SequenceEqual(sourceBytes) &&
                File.ReadAllBytes(controlPath).AsSpan().SequenceEqual(controlBytes) &&
                File.GetLastWriteTimeUtc(pagePath) == pageMtime && File.GetLastWriteTimeUtc(controlPath) == controlMtime &&
                Directory.EnumerateFileSystemEntries(checkout).Order(StringComparer.Ordinal)
                    .SequenceEqual(new[] { pagePath, controlPath }.Order(StringComparer.Ordinal));
        }
        finally
        {
            window?.Close();
            vm?.CloseOrchestration();
            fixture.Delete(recursive: true);
        }

        static InlineFileChip Chip(string path) => new() { File = new(Path.GetFileName(path), path, null, "", "DOC") };
    }
}
