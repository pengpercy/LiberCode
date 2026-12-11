using System.Buffers.Binary;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexGeneratedImageTests
{
    [Fact]
    public async Task SnapshotRejectsForeignPathsLinksAndOversizedDimensions()
    {
        using var fixture = new ImageFixture();
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg==");
        var nativePath = Path.Combine(fixture.ThreadFolder, "output.png");
        await File.WriteAllBytesAsync(nativePath, png);
        var saved = await fixture.Snapshot(nativePath);
        Assert.NotNull(saved);
        Assert.Equal(png, await File.ReadAllBytesAsync(saved.FilePath));
        Assert.Equal(saved, await GeneratedImageStore.SnapshotInlinePngAsync(Convert.ToBase64String(png),
            Path.Combine(fixture.Home, "snapshots"), CancellationToken.None));
        Assert.Null(await GeneratedImageStore.SnapshotInlinePngAsync("not-base64!", Path.Combine(fixture.Home, "snapshots"), CancellationToken.None));
        Assert.Null(await fixture.Snapshot(Path.Combine(fixture.ThreadFolder, "..", "native-fixture", "output.png")));
        var foreign = Path.Combine(fixture.Home, "foreign.png");
        await File.WriteAllBytesAsync(foreign, png);
        Assert.Null(await fixture.Snapshot(foreign));
        if (!OperatingSystem.IsWindows())
        {
            var link = Path.Combine(fixture.ThreadFolder, "link.png");
            File.CreateSymbolicLink(link, foreign);
            Assert.Null(await fixture.Snapshot(link));
        }
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16, 4), uint.MaxValue);
        await File.WriteAllBytesAsync(nativePath, png);
        Assert.Null(await fixture.Snapshot(nativePath));
    }

    [Fact]
    public async Task GeneratedImageSizeSurvivesRestartAndRejectsATruncatedSnapshot()
    {
        using var fixture = new ImageFixture();
        const string encoded = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg==";
        var root = Path.Combine(fixture.Home, "snapshots");
        var database = Path.Combine(fixture.Home, "workspace.db");
        var png = Convert.FromBase64String(encoded);
        var snapshot = await GeneratedImageStore.SnapshotInlinePngAsync(encoded, root, CancellationToken.None);
        Assert.NotNull(snapshot);
        var model = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
        string id;
        using (var store = new SqliteOrchestrationEngine(database))
        {
            id = store.CreateThread("fixture", "Fixture", "Thread", model).ThreadId;
            store.AppendTurn(id, "draw", "done", model,
                activities: [new("image", ActivityKind.Tool, "Generated image", "", DateTimeOffset.UtcNow.ToString("O"),
                    Lifecycle: TurnActivityLifecycle.Completed, GeneratedImage: snapshot)]);
        }

        using var reopened = new SqliteOrchestrationEngine(database);
        var turn = Assert.Single(reopened.GetThread(id)!.Turns);
        var saved = Assert.Single(turn.Activities!).GeneratedImage;
        Assert.Equal(snapshot, saved);
        var completed = Assert.Single(reopened.GetEvents(id), item => item.EventType == "turn.completed");
        using var eventData = JsonDocument.Parse(completed.PayloadJson);
        var eventImage = eventData.RootElement.GetProperty("activities")[0].GetProperty("generatedImage");
        Assert.Equal(png.LongLength, eventImage.GetProperty("verifiedSizeBytes").GetInt64());
        Assert.DoesNotContain(encoded, completed.PayloadJson);
        Assert.Equal(SentAttachmentStatus.Available, SentAttachmentPresentation.Inspect(saved!, root).Status);

        // Leave the structure/header recognisable but lose its trailing bytes.
        await File.WriteAllBytesAsync(snapshot.FilePath, png[..^8]);
        Assert.Equal(SentAttachmentStatus.Unavailable, SentAttachmentPresentation.Inspect(saved!, root).Status);
        Assert.False(SentAttachmentPresentation.TryOpenRaster(saved!, root, out _));
        Assert.Equal(png[..^8], await File.ReadAllBytesAsync(snapshot.FilePath));
        Assert.Equal(snapshot, Assert.Single(Assert.Single(reopened.GetThread(id)!.Turns).Activities!).GeneratedImage);
    }

    [Fact]
    public async Task CodexStreamsOnlyOwnSuccessfulImageBeforeSettlingEvenWhenFileEventIsLate()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new ImageFixture();
        var exe = await ExecutableFixture.WriteAsync(Path.Combine(fixture.Home, "codex-fixture"), Script);
        using var driver = new CodexCliDriver();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var request = new ProviderTurnRequest(fixture.Home, "Fixture", new("fixture", ProviderDriverKind.Codex, "fixture", ""),
            RuntimeMode.ApprovalRequired, InteractionMode.Default, new(exe, [],
                new Dictionary<string, string> { ["CODEX_HOME"] = fixture.Home }));
        var items = new List<ProviderStreamEvent>();
        await foreach (var evt in driver.ExecuteTurnAsync(request, timeout.Token)) items.Add(evt);
        var images = items.Where(e => e.Kind == ProviderStreamEventKind.GeneratedImage).ToArray();
        Assert.Equal(2, images.Length);
        var inline = Assert.IsType<ProviderGeneratedImage>(images[0].Image);
        Assert.Null(inline.SavedPath);
        Assert.StartsWith("iVBOR", inline.InlineBase64);
        var output = Assert.IsType<ProviderGeneratedImage>(images[1].Image);
        Assert.Equal(fixture.Home, output.CodexHome);
        Assert.Equal("native-fixture", output.ThreadId);
        Assert.Equal(Path.Combine(fixture.ThreadFolder, "output.png"), output.SavedPath);
        Assert.Null(output.InlineBase64);
        Assert.Equal(ProviderStreamEventKind.Completed, items[^1].Kind);
    }

    private sealed class ImageFixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("libercode-output-image-");
        public string Home => _directory.FullName;
        public string ThreadFolder => Directory.CreateDirectory(Path.Combine(Home, "generated_images", "native-fixture")).FullName;
        public Task<MessageAttachment?> Snapshot(string path) => GeneratedImageStore.SnapshotCodexPngAsync(Home,
            "native-fixture", path, Path.Combine(Home, "snapshots"), CancellationToken.None);
        public void Dispose() => _directory.Delete(recursive: true);
    }

    private const string Script = """
        #!/bin/sh
        while IFS= read -r line; do
          id=${line#*\"id\":}; id=${id%%,*}
          case "$line" in
            *'"method":"initialize"'*) printf '{"id":%s,"result":{"userAgent":"fixture"}}\n' "$id" ;;
            *'"method":"initialized"'*) ;;
            *'"method":"thread/start"'*) printf '{"id":%s,"result":{"thread":{"id":"native-fixture"}}}\n' "$id" ;;
            *'"method":"turn/start"'*)
              printf '{"id":%s,"result":{"turn":{"id":"turn-fixture"}}}\n' "$id"
              printf '%s\n' '{"method":"item/started","params":{"threadId":"native-fixture","turnId":"turn-fixture","item":{"type":"imageGeneration","id":"image"}}}'
              printf '%s\n' '{"method":"item/completed","params":{"threadId":"foreign","turnId":"turn-fixture","item":{"type":"imageGeneration","id":"image","status":"completed","savedPath":"/foreign.png"}}}'
              printf '%s\n' '{"method":"item/completed","params":{"threadId":"native-fixture","turnId":"turn-fixture","item":{"type":"imageGeneration","id":"failed","status":"failed","savedPath":"/failed.png"}}}'
              printf '%s\n' '{"method":"item/completed","params":{"threadId":"native-fixture","turnId":"turn-fixture","item":{"type":"imageGeneration","id":"inline","status":"completed","result":"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg=="}}}'
              printf '%s\n' '{"method":"turn/completed","params":{"threadId":"native-fixture","turn":{"id":"turn-fixture","status":"completed"}}}'
              printf '{"method":"item/completed","params":{"threadId":"native-fixture","turnId":"turn-fixture","item":{"type":"imageGeneration","id":"image","status":"completed","savedPath":"%s/generated_images/native-fixture/output.png"}}}\n' "$CODEX_HOME"
              ;;
            *) exit 17 ;;
          esac
        done
        """;
}
