using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDocxLongParagraphBoundary(bool nearDisplayBudget = false, bool manyDisplayRuns = false)
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-docx-paragraph-boundary";
        const string draft = "Keep my unrelated draft.";
        const string fileName = "long-paragraph.docx";
        const string word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        using var fixture = new TempInspectorFindDirectory();
        var checkout = fixture.Root.CreateSubdirectory("checkout");
        var path = Path.Combine(checkout.FullName, fileName);
        var paddingRun = nearDisplayBudget ? "<w:r><w:t>" + new string('k', 128 * 1024 - 4) + "</w:t></w:r>" : "";
        using (var destination = File.Create(path))
        using (var archive = new ZipArchive(destination, ZipArchiveMode.Create))
        using (var part = archive.CreateEntry("word/document.xml",
            manyDisplayRuns ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open())
            part.Write(Encoding.UTF8.GetBytes(manyDisplayRuns
                ? $"<w:document xmlns:w=\"{word}\"><w:body>" + string.Concat(Enumerable.Range(1, 4001)
                    .Select(n => $"<w:p><w:r><w:t>Paragraph {n:D4}</w:t></w:r></w:p>")) + "</w:body></w:document>"
                : $"""
                <w:document xmlns:w="{word}"><w:body>
                <w:p><w:r><w:t>Kept</w:t></w:r>{paddingRun}</w:p>
                <w:p><w:r><w:t>{new string('x', 140_000)}</w:t></w:r></w:p>
                <w:p><w:r><w:t>Not reached</w:t></w:r></w:p>
                </w:body></w:document>
                """));
        var original = File.ReadAllBytes(path);
        using (var archive = ZipFile.OpenRead(path))
        using (var entry = archive.GetEntry("word/document.xml")!.Open())
        {
            var document = XDocument.Load(entry);
            var text = document.Descendants(XName.Get("t", word)).Select(e => e.Value).ToArray();
            if (manyDisplayRuns)
                Require(text.Length == 4001 && text[0] == "Paragraph 0001" && text[^1] == "Paragraph 4001",
                    "the real archive carries exactly one clearly labeled paragraph over the admitted display limit");
            else Require(text.Length == (nearDisplayBudget ? 4 : 3) && text[0] == "Kept" && text[^2].Length == 140_000 &&
                text[^2].All(c => c == 'x') && text[^1] == "Not reached" &&
                (!nearDisplayBudget || text[0].Length + text[1].Length == 128 * 1024),
                "the real fixture has the exact complete-prefix and 140,000-character paragraph before a trailing paragraph");
        }

        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.Root.FullName, "fixture.db"));
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("project.location:" + project, checkout.FullName);
        var thread = store.CreateThread(project, "Fixture", "Bounded Word reader", Selection);
        store.WriteComposerDraft(thread.ThreadId, draft);
        var vm = new MainWindowViewModel(store) { ActiveThread = thread, IsRightPanelOpen = true };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var panel = new RightPanelTabs { DataContext = vm };
        var window = new Window { Width = 900, Height = 690, Content = panel, DataContext = vm };
        window.Show();
        try
        {
            vm.SelectInspectorTabCommand.Execute("Files");
            Button? Row() => panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button => button.IsEffectivelyVisible &&
                button.Classes.Contains("file-tree-row") && button.CommandParameter is FileTreeNode { IsDirectory: false } node &&
                node.Name == fileName);
            for (var i = 0; i < 150 && Row() is null; i++) Pump(20);
            Require(Row() is not null, "actual Files mounts the exact local Word package");
            Click(window, Row()!);
            var title = panel.FindControl<TextBlock>("InspectorFileTitle")!;
            var styled = panel.FindControl<InspectorStyledTextBlock>("InspectorStyledPreview")!;
            for (var i = 0; i < 150 && (styled.Document is null || !styled.IsEffectivelyVisible); i++) Pump(20);
            var expectedFirst = manyDisplayRuns ? "Paragraph 0001" : "Kept";
            Require(vm.ActiveInspectorFile?.FullPath == path && title.Text == fileName,
                "the physical click selects the exact local Word file rather than any neighboring fallback");
            Require(styled.IsEffectivelyVisible && styled.Document is not null && styled.Inlines.OfType<Run>().Any(r => r.Text == expectedFirst),
                manyDisplayRuns
                    ? "native DOCX display-run prefix red: a safe many-paragraph Word file shows its bounded complete prefix"
                    : "actual native Word preview mounted the exact kept paragraph");
            var rendered = string.Concat(styled.Inlines.OfType<Run>().Select(r => r.Text));
            var localText = typeof(MainWindowViewModel).Assembly.GetType("LiberCode.ViewModels.UiText")!
                .GetMethod("T", BindingFlags.Static | BindingFlags.Public)!;
            var label = (string)localText.Invoke(null, ["内容过长，预览已截断。"])!;
            if ((bool)localText.DeclaringType!.GetProperty("IsEnglish", BindingFlags.Static | BindingFlags.Public)!.GetValue(null)!)
                Require(label == "The preview was truncated because the content is too long.",
                    "the exact body-truncation notice has an English localization");
            if (manyDisplayRuns)
                Require(rendered.Contains("Paragraph 0250", StringComparison.Ordinal) &&
                    rendered.Contains(label, StringComparison.Ordinal) && rendered.IndexOf(label, StringComparison.Ordinal) == rendered.LastIndexOf(label, StringComparison.Ordinal) &&
                    !rendered.Contains("Paragraph 4001", StringComparison.Ordinal),
                    "the actual styled view shows a bounded readable prefix and its notice without exposing omitted body rows");
            else Require(rendered.Length <= 128 * 1024 && rendered.Contains("Kept", StringComparison.Ordinal) && rendered.Contains(label, StringComparison.Ordinal) &&
                !rendered.Contains(new string('x', 64), StringComparison.Ordinal) && !rendered.Contains("Not reached", StringComparison.Ordinal),
                "native Word preview stops at the last complete body paragraph and shows a truncation notice");
            Require(!vm.IsInspectorTextEditing && !vm.CanEditInspectorText &&
                File.ReadAllBytes(path).SequenceEqual(original) && store.ReadComposerDraft(thread.ThreadId) == draft &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "the read-only body prefix neither rewrites the original Word bytes nor touches the owning draft");
            Console.WriteLine("Native DOCX paragraph boundary accepted: exact complete prefix, omitted oversized and later blocks, original bytes preserved.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }
}
