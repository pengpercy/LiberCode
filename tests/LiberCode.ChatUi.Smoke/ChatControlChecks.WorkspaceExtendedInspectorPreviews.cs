using System.IO.Compression;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void WorkspaceExtendedInspectorPreviews()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-extended-inspector-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var rtf = Path.Combine(root, "formatted.rtf");
            File.WriteAllText(rtf, """{\rtf1\ansi{\fonttbl hidden}Hello \b bold\b0\par \u945? <markup>}""");
            var ods = Path.Combine(root, "workbook.ods");
            using (var archive = new ZipArchive(File.Create(ods), ZipArchiveMode.Create))
            using (var content = new StreamWriter(archive.CreateEntry("content.xml").Open()))
                content.Write("""
                    <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                      xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
                      xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0">
                      <office:body><office:spreadsheet><table:table table:name="Budget">
                        <table:table-row><table:table-cell><text:p>Research &amp; design</text:p></table:table-cell></table:table-row>
                      </table:table></office:spreadsheet></office:body>
                    </office:document-content>
                    """);

            store.WriteSetting("project.location:extended-preview", root);
            var thread = store.CreateThread("extended-preview", "Fixture", "Extended preview", Selection);
            vm = new MainWindowViewModel(store) { ActiveThread = thread };
            var inspector = new RightPanelTabs();
            var rtfChip = Chip(rtf);
            var odsChip = Chip(ods);
            var links = new StackPanel { Children = { rtfChip, odsChip } };
            var host = new Grid { ColumnDefinitions = new("250,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 950, Height = 550, Content = host, DataContext = vm };
            window.Show();
            Pump(160);

            Click(window, (Button)rtfChip.Content!);
            for (var i = 0; i < 100 && vm.InspectorRtfDocument is null; i++) Pump(25);
            var surface = inspector.FindControl<InspectorRtfTextBlock>("InspectorRtfPreview");
            Require(vm.ActiveInspectorFile?.FullPath == rtf && surface?.IsEffectivelyVisible == true &&
                surface.Inlines is { } runs && runs.OfType<Run>().Any(run => run.Text == "bold" && run.FontWeight == FontWeight.Bold) &&
                runs.OfType<Run>().Any(run => run.Text?.Contains("α <markup>", StringComparison.Ordinal) == true) &&
                !vm.InspectorFileText.Contains("hidden", StringComparison.Ordinal),
                "native RTF preview shows styled Unicode and never interprets markup or destination text");

            Click(window, (Button)odsChip.Content!);
            for (var i = 0; i < 100 && !vm.InspectorFileText.Contains("Research & design", StringComparison.Ordinal); i++) Pump(25);
            Require(vm.ActiveInspectorFile?.FullPath == ods && vm.InspectorRtfDocument is null && surface?.IsEffectivelyVisible == false &&
                vm.InspectorFileText.Contains("Budget", StringComparison.Ordinal) &&
                vm.InspectorFileText.Contains("Research & design", StringComparison.Ordinal),
                "native ODS preview changes from rich text to the scoped workbook and shows its saved sheet name and value");
            Console.WriteLine("T3 rich previews: native inert RTF styles and scoped saved ODS values.");
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, []);
            fixture.Delete(recursive: true);
        }

        static InlineFileChip Chip(string path) => new() { File = new(Path.GetFileName(path), path, null, "", "DOC") };
    }
}
