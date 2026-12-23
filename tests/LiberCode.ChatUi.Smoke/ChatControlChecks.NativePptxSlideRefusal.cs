using System.IO.Compression;
using System.Reflection;
using System.Text;
using Avalonia;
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
    internal static void NativePptxSlideRefusal()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-pptx-slide-refusal-fixture";
        const string pns = "http://schemas.openxmlformats.org/presentationml/2006/main";
        const string ans = "http://schemas.openxmlformats.org/drawingml/2006/main";
        const string rns = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string rels = "http://schemas.openxmlformats.org/package/2006/relationships";
        const string first = "First logical slide";
        const string second = "Second logical slide";
        const string firstBody = "First ordinary paragraph";
        const string secondBody = "Second ordinary paragraph";
        const string unavailable = "Could not read the current project files";
        var fixture = Directory.CreateTempSubdirectory("libercode-pptx-slide-refusal-");
        using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "preview.db"));
        MainWindowViewModel? vm = null;
        Window? window = null;
        var uiText = typeof(MainWindowViewModel).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var language = uiText.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var oldLanguage = (string)language.GetValue(null)!;
        var setLanguage = uiText.GetMethod("SetLanguage")!;
        try
        {
            var root = fixture.CreateSubdirectory("repo").FullName;
            var pptx = Path.Combine(root, "meeting.pptx");
            var peer = Path.Combine(root, "note.txt");
            var invalid = Path.Combine(root, "invalid.pptx");
            using (var archive = new ZipArchive(File.Create(pptx), ZipArchiveMode.Create))
            {
                Put("[Content_Types].xml", """
                    <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                      <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                      <Default Extension="xml" ContentType="application/xml"/>
                      <Override PartName="/ppt/presentation.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"/>
                      <Override PartName="/ppt/slides/slide1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slide+xml"/>
                      <Override PartName="/ppt/slides/slide2.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slide+xml"/>
                    </Types>
                    """);
                Put("_rels/.rels", $"""
                    <Relationships xmlns="{rels}">
                      <Relationship Id="rId1" Type="{rns}/officeDocument" Target="ppt/presentation.xml"/>
                    </Relationships>
                    """);
                // ZIP storage and relationship order both put slide1 before
                // slide2; only the presentation declaration chooses display order.
                Put("ppt/slides/slide1.xml", Slide(second, secondBody));
                Put("ppt/slides/slide2.xml", Slide(first, firstBody));
                Put("ppt/presentation.xml", $"""
                    <p:presentation xmlns:p="{pns}" xmlns:r="{rns}">
                      <p:sldIdLst><p:sldId id="256" r:id="rId2"/><p:sldId id="257" r:id="rId1"/></p:sldIdLst>
                      <p:sldSz cx="9144000" cy="6858000"/>
                      <p:notesSz cx="6858000" cy="9144000"/>
                    </p:presentation>
                    """);
                Put("ppt/_rels/presentation.xml.rels", $"""
                    <Relationships xmlns="{rels}">
                      <Relationship Id="rId1" Type="{rns}/slide" Target="slides/slide1.xml"/>
                      <Relationship Id="rId2" Type="{rns}/slide" Target="slides/slide2.xml"/>
                    </Relationships>
                    """);
                void Put(string path, string xml)
                {
                    using var writer = new StreamWriter(archive.CreateEntry(path).Open(), new UTF8Encoding(false));
                    writer.Write(xml);
                }
            }
            var source = File.ReadAllBytes(pptx);
            File.WriteAllBytes(invalid, source);
            using (var broken = ZipFile.Open(invalid, ZipArchiveMode.Update))
            {
                broken.GetEntry("ppt/slides/slide1.xml")!.Delete();
                using var writer = new StreamWriter(broken.CreateEntry("ppt/slides/slide1.xml").Open(), new UTF8Encoding(false));
                writer.Write($"<p:sld xmlns:p=\"{pns}\"><p:cSld/></p:sld>");
            }
            var invalidSource = File.ReadAllBytes(invalid);
            File.WriteAllText(peer, "Unrelated ordinary note\n");
            store.WriteSetting("language", "English");
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root);
            var thread = store.CreateThread(project, "Fixture", "PowerPoint slides", Selection);
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "synthetic local PPTX fixture disables background updates");
            var workspace = vm = new MainWindowViewModel(store) { ActiveThread = thread };
            setLanguage.Invoke(null, ["English"]);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var inspector = new RightPanelTabs();
            var pptxChip = Chip(pptx);
            var peerChip = Chip(peer);
            var invalidChip = Chip(invalid);
            var links = new StackPanel { Children = { pptxChip, invalidChip, peerChip } };
            var host = new Grid { ColumnDefinitions = new("190,*"), Children = { links, inspector } };
            Grid.SetColumn(inspector, 1);
            window = new Window { Width = 1120, Height = 740, Content = host, DataContext = workspace };
            window.Show(); window.Activate(); Pump(150);

            var fileLines = inspector.FindControl<ItemsControl>("FileLines")!;
            Press((Button)pptxChip.Content!, "physical ordinary PPTX");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == pptx && fileLines.IsEffectivelyVisible &&
                CorrectSlides(), "actual valid source mounts declared slide text");
            Press((Button)invalidChip.Content!, "physical invalid later-slide PPTX");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == invalid && fileLines.IsEffectivelyVisible &&
                workspace.InspectorFileText == unavailable &&
                !workspace.InspectorFileText.Contains(first, StringComparison.Ordinal) &&
                !workspace.InspectorFileText.Contains(second, StringComparison.Ordinal),
                "invalid later slide refuses entire preview rather than publishing plausible first prefix or stale earlier owner");
            Require(!workspace.CanStartInspectorTextEdit && !workspace.IsInspectorTextEditing &&
                File.ReadAllBytes(invalid).SequenceEqual(invalidSource) && Immutable(),
                "refusal and valid package remain immutable");
            Press((Button)pptxChip.Content!, "physical valid owner returns");
            WaitFor(() => workspace.ActiveInspectorFile?.FullPath == pptx && CorrectSlides(),
                "new valid owner can mount its own complete slide sequence after refusal");
            Require(Immutable() && File.ReadAllBytes(invalid).SequenceEqual(invalidSource),
                "both source packages and peer stay exact");
            Console.WriteLine("native PPTX slide refusal accepted: malformed later slide publishes no earlier content, valid owner recovers, source bytes unchanged");

            bool CorrectSlides()
            {
                var text = workspace.InspectorFileText;
                var one = text.IndexOf(first, StringComparison.Ordinal);
                var bodyOne = text.IndexOf(firstBody, StringComparison.Ordinal);
                var two = text.IndexOf(second, StringComparison.Ordinal);
                var bodyTwo = text.IndexOf(secondBody, StringComparison.Ordinal);
                return one >= 0 && one < bodyOne && bodyOne < two && two < bodyTwo &&
                    text.LastIndexOf(first, StringComparison.Ordinal) == one &&
                    text.LastIndexOf(second, StringComparison.Ordinal) == two;
            }

            bool Immutable() => File.ReadAllBytes(pptx).SequenceEqual(source) &&
                File.ReadAllText(peer) == "Unrelated ordinary note\n" &&
                store.GetThread(thread.ThreadId)!.Turns.Count == 0;

            void Press(Button button, string reason)
            {
                Point? hit = null;
                button.BringIntoView();
                WaitFor(() =>
                {
                    if (button is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                        Bounds: { Width: > 0, Height: > 0 } }) return false;
                    foreach (var y in new[] { .5, .85, .15 })
                        foreach (var x in new[] { .5, .85, .15 })
                            if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window!) is { } point &&
                                window!.InputHitTest(point) is Visual visual &&
                                (ReferenceEquals(visual, button) || button.IsVisualAncestorOf(visual)))
                            {
                                hit = point;
                                return true;
                            }
                    return false;
                }, reason);
                window!.MouseMove(hit!.Value); window.MouseDown(hit.Value, MouseButton.Left);
                window.MouseUp(hit.Value, MouseButton.Left); Pump(120);
            }
        }
        finally
        {
            window?.Close();
            if (vm is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            setLanguage.Invoke(null, [oldLanguage]);
            fixture.Delete(recursive: true);
        }

        static InlineFileChip Chip(string path) => new() { File = new(Path.GetFileName(path), path, null, "", "DOC") };

        string Slide(string title, string body) => $"""
            <p:sld xmlns:p="{pns}" xmlns:a="{ans}" xmlns:r="{rns}">
              <p:cSld><p:spTree>
                <p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr>
                <p:grpSpPr/>
                <p:sp>
                  <p:nvSpPr><p:cNvPr id="2" name="Title 1"/><p:cNvSpPr/><p:nvPr><p:ph type="title"/></p:nvPr></p:nvSpPr>
                  <p:spPr/><p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:t>{title}</a:t></a:r></a:p></p:txBody>
                </p:sp>
                <p:sp>
                  <p:nvSpPr><p:cNvPr id="3" name="Content 2"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr>
                  <p:spPr/><p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:t>{body}</a:t></a:r></a:p></p:txBody>
                </p:sp>
              </p:spTree></p:cSld>
              <p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr>
            </p:sld>
            """;
    }
}
