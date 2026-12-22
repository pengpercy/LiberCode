using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Line = Avalonia.Controls.Shapes.Line;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeMermaidAttachmentPreview(bool checkSourceDisclosure = false)
    {
        const string source = "flowchart LR\nA --> B";
        const string unsafeSource = "flowchart LR\nA --> B\nclick A \"https://fixture.invalid/\"";
        var temp = Directory.CreateTempSubdirectory("libercode-native-mermaid-");
        try
        {
            using var db = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "fixture.db"));
            var root = temp.CreateSubdirectory("attachments").FullName;
            var thread = db.CreateThread("mermaid-fixture", "Fixture", "Diagram", Selection);
            // Neutral inert label/metadata syntax; this witness contains no destination or resource payload.
            const string marked = "flowchart LR\nA[\"<img alt=fixture>\"] --> B";
            const string metadata = "flowchart LR\nA@{ shape: rect } --> B";
            var fixtures = new List<MessageAttachment> { Saved("diagram.mmd", source), Saved("unsupported.mmd", unsafeSource) };
            if (checkSourceDisclosure)
            {
                fixtures.Add(Saved("markup.mmd", marked));
                fixtures.Add(Saved("metadata.mmd", metadata));
            }
            db.AppendTurn(thread.ThreadId, "Read the diagram", "Here it is.", Selection,
                attachments: fixtures);
            var saved = db.GetThread(thread.ThreadId)!;
            var workspace = new MainWindowViewModel(db, staticPreview: true) { ActiveThread = saved };
            workspace.ActiveTurns[0] = new ChatTurnViewModel(saved.Turns.Single(), root);
            var timeline = new MessagesTimeline { DataContext = workspace };
            var owner = new Window { Content = timeline, Width = 920, Height = 700 };
            try
            {
                owner.Show();
                Pump(230);
                var card = Card("diagram.mmd");
                Require(card.Classes.Contains("mermaidAttachmentPreview"),
                    "the actual sent Mermaid card offers a passive native owned preview");
                // A failed old route never clicks or invokes an OS launcher.
                Click(owner, card, settleMs: 120);
                var preview = AwaitWindow(owner, "MermaidAttachmentPreview");
                Require(Diagram(preview) is { IsEffectivelyVisible: true, Bounds.Width: > 0 } graph &&
                    graph.Children.OfType<Line>().Any(line => line.IsEffectivelyVisible && line.StartPoint != line.EndPoint) &&
                    graph.Children.OfType<Border>().Count(node => node.IsEffectivelyVisible) == 2,
                    "the owned frozen flowchart has two rendered nodes and a real native edge");
                var toggle = Find<Button>(preview, "MermaidSourceToggle");
                Click(preview, Find<Button>(preview, "ExpandMermaidDiagram"));
                var expanded = AwaitWindow(preview, "ExpandedMermaidDiagram");
                Require(Diagram(expanded) is { IsEffectivelyVisible: true, Bounds.Width: > 0 } large &&
                    AutomationProperties.GetName(large) is "Mermaid diagram" or "Mermaid 图表" &&
                    large.Children.OfType<Line>().Any(line => line.IsEffectivelyVisible && line.StartPoint != line.EndPoint),
                    "Expand diagram shows the actual scaled native drawing with an accessible name");
                Click(expanded, Find<Button>(expanded, "CloseExpandedMermaidDiagram"));
                Pump(120);
                Require(!expanded.IsVisible && preview.IsVisible, "closing the expanded diagram restores the original preview");
                Click(preview, toggle);
                Require(Find<TextBox>(preview, "MermaidAttachmentSource") is { IsEffectivelyVisible: true, IsReadOnly: true } literal &&
                    literal.Text == source && !Diagram(preview).IsEffectivelyVisible, "Source shows the exact owned literal text without running it");
                Click(preview, toggle);
                Require(Diagram(preview).IsEffectivelyVisible && !Find<TextBox>(preview, "MermaidAttachmentSource").IsEffectivelyVisible,
                    "Rendered returns to the original native diagram");
                preview.Close();
                Pump(100);
                Click(owner, Card("unsupported.mmd"), settleMs: 150);
                var unsupported = AwaitWindow(owner, "MermaidAttachmentPreview");
                Require(Find<TextBox>(unsupported, "MermaidAttachmentSource") is { IsEffectivelyVisible: true } fallback &&
                    fallback.Text == unsafeSource && !Find<Button>(unsupported, "ExpandMermaidDiagram").IsEffectivelyVisible &&
                    !unsupported.GetVisualDescendants().OfType<Canvas>().Any(d => d.Name == "MermaidAttachmentDrawing"),
                    "unsupported navigation syntax stays literal without a diagram or external request");
                unsupported.Close();
                Pump(80);
                if (checkSourceDisclosure)
                {
                    Console.WriteLine("Native Mermaid disclosure preflight: benign owned drawing and adjacent inert fallback are confirmed.");
                    foreach (var (file, exact) in new[] { ("markup.mmd", marked), ("metadata.mmd", metadata) })
                    {
                        Click(owner, Card(file), settleMs: 150);
                        var restricted = AwaitWindow(owner, "MermaidAttachmentPreview");
                        var reveal = Find<Button>(restricted, "MermaidSourceToggle");
                        var text = Find<TextBox>(restricted, "MermaidAttachmentSource");
                        Require(!restricted.GetVisualDescendants().OfType<Canvas>().Any(d => d.Name == "MermaidAttachmentDrawing") &&
                            !Find<Button>(restricted, "ExpandMermaidDiagram").IsEffectivelyVisible && reveal.IsEffectivelyVisible &&
                            !text.IsEffectivelyVisible,
                            "W1177 red: neutral markup or metadata must offer source without rendering a diagram");
                        Require(Find<TextBlock>(restricted, "MermaidSourceOnlyNotice").IsEffectivelyVisible &&
                            AutomationProperties.GetName(reveal) is "Show Mermaid source" or "显示 Mermaid 源码",
                            "standalone source-only mode has a readable notice and an accessible reveal action");
                        Click(restricted, reveal);
                        Require(text.IsEffectivelyVisible && text.IsReadOnly && text.Text == exact &&
                            !restricted.GetVisualDescendants().OfType<Canvas>().Any(d => d.Name == "MermaidAttachmentDrawing"),
                            "the real reveal action shows the exact owned bytes as read-only text, never as a graph");
                        restricted.Close();
                        Pump(80);
                    }
                    Console.WriteLine("Native Mermaid disclosure accepted: both neutral variants offer exact owned read-only source, no drawing.");
                }
                Require(db.GetThread(thread.ThreadId)!.Turns.Count == 1, "preview never changes or sends a conversation turn");
                Console.WriteLine("Native attached Mermaid: owned snapshot, rendered edges, expansion, exact source and inert fallback.");
            }
            finally
            {
                foreach (var child in owner.OwnedWindows.ToArray()) child.Close();
                owner.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(workspace, null);
            }

            Button Card(string name) => timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("sentAttachment") &&
                button.DataContext is SentAttachmentViewModel attachment && attachment.Name == name);
            MessageAttachment Saved(string name, string text)
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                var bucket = Directory.CreateDirectory(Path.Combine(root, Convert.ToHexString(SHA256.HashData(bytes))));
                var path = Path.Combine(bucket.FullName, name);
                File.WriteAllBytes(path, bytes);
                return new(name, "text/vnd.mermaid", path);
            }
        }
        finally { temp.Delete(recursive: true); }

        static Canvas Diagram(Window window) => Find<Canvas>(window, "MermaidAttachmentDrawing");
        static T Find<T>(Window window, string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(item => item.Name == name);
        static Window AwaitWindow(Window parent, string name)
        {
            Window? found = null;
            for (var i = 0; i < 120 && (found = parent.OwnedWindows.FirstOrDefault(child =>
                child.IsVisible && child.Name == name)) is null; i++) Pump(20);
            return found ?? throw new InvalidOperationException("Expected real native window: " + name);
        }
    }
}
