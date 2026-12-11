using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void GeneratedImageMarkdownPresentation()
    {
        const string one = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg==";
        const string rotated = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAAAAACcgYFdAAAAGmVYSWZJSSoACAAAAAEAEgEDAAEAAAAGAAAAAAAAALdIESkAAAALSURBVHicY2CAAgAACQAB+1K4qQAAAABJRU5ErkJggg==";
        var fixture = Directory.CreateTempSubdirectory("libercode-gen-markdown-");
        try
        {
            const string nativeThread = "fixture-native-thread";
            var home = fixture.CreateSubdirectory("codex").FullName;
            var nativeRoot = Directory.CreateDirectory(Path.Combine(home, "generated_images", nativeThread)).FullName;
            var root = fixture.CreateSubdirectory("attachments").FullName;

            (string Source, MessageAttachment Attachment) Import(string name, string png)
            {
                var path = Path.Combine(nativeRoot, name);
                File.WriteAllBytes(path, Convert.FromBase64String(png));
                // Run fixture I/O off the UI context before synchronously
                // inspecting the dispatcher-owned window and visual tree.
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var stored = Task.Run(() => GeneratedImageStore.SnapshotCodexPngAsync(home, nativeThread, path, root, timeout.Token))
                    .WaitAsync(timeout.Token).GetAwaiter().GetResult();
                Require(stored is not null, "a PNG from the fixture's exact owned provider thread can enter the managed store");
                File.Delete(path); // Existing embeds must use the owned bytes, not the now-missing original.
                return (path, stored!);
            }

            var first = Import("first with space.png", rotated);
            var second = Import("second.png", one);
            // Windows can't create the POSIX fixture; Windows/UNC syntax is
            // exercised in the pure frozen test, never opened as a filesystem source.
            var reserved = Import(OperatingSystem.IsWindows() ? "reserved #%.png" : "reserved #?%25&copy;\\!\n<x>.png", rotated);
            string[] sources = [first.Source, second.Source, reserved.Source];

            var db = Path.Combine(fixture.FullName, "chat.db");
            string id;
            using (var store = new SqliteOrchestrationEngine(db))
            {
                id = store.CreateThread("generated-markdown", "Fixture", "Native generated embeds", Selection).ThreadId;
                var plain = new[] { Activity(first, "first"), Activity(second, "second"), Activity(first, "repeat") };
                store.AppendTurn(id, "", "Done.", Selection, activities: plain);
                var final = $"Local ![first card][ref]\n\n[ref]: <{first.Source}>\n\n![remote](file://host.invalid/share/blocked.png)";
                store.AppendTurn(id, "", final, Selection, activities: plain);
                var escaped = GeneratedImageMarkdown.AppendEmbeds("Special path.", [reserved.Source])
                    .Replace("![](", "![reserved card](", StringComparison.Ordinal);
                escaped += $"\n\n![other turn](<{second.Attachment.FilePath}>)\n\n![opaque unknown](libercode-generated-image:unknown)";
                store.AppendTurn(id, "", escaped, Selection, activities: [Activity(reserved, "reserved")]);
            }

            using var engine = new SqliteOrchestrationEngine(db);
            var thread = engine.GetThread(id)!;
            var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
            for (var i = 0; i < thread.Turns.Count; i++)
                workspace.ActiveTurns[i] = new ChatTurnViewModel(thread.Turns[i], root);
            var plainModel = workspace.ActiveTurns[0];
            var matching = workspace.ActiveTurns[1];
            var escapedModel = workspace.ActiveTurns[2];
            Require(plainModel.GeneratedImages.Count == 2 && plainModel.AssistantDisplayMarkdown == "Done.",
                "native plain reply leaves two first-seen cards and deduplicates the repeated generated snapshot");
            Require(matching.GeneratedImages.Count == 1 && matching.AssistantDisplayMarkdown != matching.AssistantMessage &&
                matching.AssistantMessage == thread.Turns[1].AssistantMarkdown &&
                matching.AssistantDisplayMarkdown.Contains("file://host.invalid/share/blocked.png", StringComparison.Ordinal),
                "native reference reuses one verified image, keeps the other card, preserves raw transcript and does not rewrite a remote URL");
            Require(escapedModel.GeneratedImages.Count == 0 && escapedModel.AssistantDisplayMarkdown != escapedModel.AssistantMessage &&
                thread.Turns[2].Activities[0].GeneratedImageSourceKey == GeneratedImageMarkdown.PathIdentity(sources[2]),
                "persisted hashed origin matches reserved/escaped POSIX filename without exposing or reopening it");

            var timeline = new MessagesTimeline { DataContext = workspace };
            var window = new Window { Width = 1000, Height = 1300, Content = timeline };
            window.Show();
            try
            {
                Pump(420);
                var imageButtons = timeline.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("assistantImage")).ToArray();
                Require(imageButtons.Count(button => Equals(AutomationProperties.GetName(button), "first card")) == 1 &&
                    imageButtons.Count(button => Equals(AutomationProperties.GetName(button), "reserved card")) == 1 &&
                    imageButtons.All(button => AutomationProperties.GetName(button) is not ("remote" or "other turn" or "opaque unknown")),
                    "proof: native image controls mount the exact same-turn aliases; remote, another turn and opaque unknown are inert");
                var reservedButton = imageButtons.Single(button => Equals(AutomationProperties.GetName(button), "reserved card"));
                Click(window, reservedButton, 125);
                var preview = window.OwnedWindows.OfType<ImagePreviewWindow>().SingleOrDefault(item => item.IsVisible);
                Require(preview?.GetVisualDescendants().OfType<ZoomImageCanvas>().Single().Source?.PixelSize.Width == 3,
                    "native reserved-character Markdown image opens the authorized managed full-size snapshot");
                preview!.Close();
            }
            finally { window.Close(); }
        }
        finally { fixture.Delete(recursive: true); }
        Console.WriteLine("Generated image Markdown: persisted aliases, no duplicate cards, reserved paths, managed zoom and blocked remote URL.");

        static TurnActivityItem Activity((string Source, MessageAttachment Attachment) item, string id) =>
            new(id, ActivityKind.Tool, "Generate image", "", Time, Lifecycle: TurnActivityLifecycle.Completed,
                GeneratedImage: item.Attachment, GeneratedImageSourceKey: GeneratedImageMarkdown.PathIdentity(item.Source));
    }
}
