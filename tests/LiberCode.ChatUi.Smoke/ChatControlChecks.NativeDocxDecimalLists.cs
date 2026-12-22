using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDocxDecimalLists()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string wordNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        const string packageNs = "http://schemas.openxmlformats.org/package/2006/relationships";
        const string relNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
        const string project = "native-docx-decimal-lists", name = "local-lists.docx", draft = "Do not send this draft.";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var file = Path.Combine(checkout.FullName, name);
        static string Paragraph(string text, int id, string style = "") =>
            $"""<w:p><w:pPr>{style}<w:numPr><w:ilvl w:val="0"/><w:numId w:val="{id}"/></w:numPr></w:pPr><w:r><w:t>{text}</w:t></w:r></w:p>""";
        var body = Paragraph("Alpha", 1) + Paragraph("Beta", 2, """<w:pStyle w:val="strong"/>""") +
            Paragraph("Gamma", 1) + "<w:p><w:r><w:t>Plain paragraph</w:t></w:r></w:p>";
        var parts = new Dictionary<string, string>
        {
            ["word/document.xml"] = $"""<w:document xmlns:w="{wordNs}"><w:body>{body}</w:body></w:document>""",
            ["word/numbering.xml"] = $"""
                <w:numbering xmlns:w="{wordNs}">
                <w:abstractNum w:abstractNumId="0"><w:lvl w:ilvl="0"><w:start w:val="3"/>
                <w:numFmt w:val="decimal"/><w:lvlText w:val="%1."/></w:lvl></w:abstractNum>
                <w:num w:numId="1"><w:abstractNumId w:val="0"/></w:num>
                <w:num w:numId="2"><w:abstractNumId w:val="0"/></w:num></w:numbering>
                """,
            ["word/styles.xml"] = $"""
                <w:styles xmlns:w="{wordNs}"><w:style w:type="paragraph" w:styleId="strong">
                <w:rPr><w:b/></w:rPr></w:style></w:styles>
                """,
            ["word/_rels/document.xml.rels"] = $"""
                <Relationships xmlns="{packageNs}">
                <Relationship Id="num" Type="{relNs}numbering" Target="numbering.xml"/>
                <Relationship Id="style" Type="{relNs}styles" Target="styles.xml"/></Relationships>
                """
        };
        using (var package = ZipFile.Open(file, ZipArchiveMode.Create))
            foreach (var (path, xml) in parts)
                using (var stream = package.CreateEntry(path).Open()) stream.Write(Encoding.UTF8.GetBytes(xml));
        var bytes = SHA256.HashData(File.ReadAllBytes(file));
        using (var package = ZipFile.OpenRead(file))
        using (var stream = package.GetEntry("word/numbering.xml")!.Open())
        {
            XNamespace w = wordNs;
            var xml = XDocument.Load(stream);
            Require(xml.Root!.Elements(w + "num").Select(num => (string?)num.Attribute(w + "numId")).SequenceEqual(["1", "2"]),
                "the independent OPC read confirms two concrete distinct numbering instances");
        }

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Local DOCX numbering", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true, IsTerminalOpen = false };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 720, Height = 650, Content = panel, DataContext = vm };
        window.Show();
        window.Activate();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            var preview = panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview")!;
            Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("file-tree-row") &&
                button.CommandParameter is FileTreeNode node && !node.IsDirectory && node.Name == name);
            WaitFor(() => Row() is not null, "the actual Files tree offers the exact local DOCX");
            Click(window, Row()!);
            WaitFor(() => preview.IsEffectivelyVisible && preview.Document is not null &&
                vm.ActiveInspectorFile?.FullPath == file &&
                Runs().Any(run => run.Text == "Plain paragraph"), "real native Files preview displays the known unnumbered paragraph");
            Console.WriteLine("Native DOCX numbering preflight: exact selected local ZIP, two list instances and plain paragraph mounted.");
            var rows = Runs().Where(run => !string.IsNullOrWhiteSpace(run.Text)).ToArray();
            Require(rows.Select(run => run.Text).SequenceEqual(["3. Alpha", "3. Beta", "4. Gamma", "Plain paragraph"]),
                "W1174 red: mounted Word preview renders each independent decimal list marker in the exact sequence");
            Require(rows[1].FontWeight == FontWeight.Bold && rows[0].FontWeight != FontWeight.Bold &&
                !vm.CanEditInspectorText && !vm.IsInspectorTextEditing && store.ReadComposerDraft(thread.ThreadId) == draft &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0 && SHA256.HashData(File.ReadAllBytes(file)).SequenceEqual(bytes),
                "numbered preview retains the original run style, bytes, draft, and read-only state");
            Console.WriteLine("Native DOCX numbering accepted: exact independent markers and immutable styled local preview.");

            Run[] Runs() => preview.Inlines.OfType<Run>().ToArray();
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
    }
}
