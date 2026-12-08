using System.Security.Cryptography;
using LiberCode.Contracts;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerDraftExchangeTests
{
    [Fact]
    public async Task ScopedExchangeVerifiesMissingAndCorruptObjectsAndDeduplicatesCas()
    {
        var folder = Directory.CreateTempSubdirectory("lc-draft-exchange-");
        try
        {
            var source = new ComposerQueueFiles(Path.Combine(folder.FullName, "source"));
            var target = new ComposerQueueFiles(Path.Combine(folder.FullName, "target"));
            var data = "fixture bytes"u8.ToArray();
            var file = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(data)), "notes.txt", "application/octet-stream", data.LongLength);
            await source.SaveAsync(file, new MemoryStream(data), default);
            var original = new ComposerDraftExchangePackage(1, "p", "t", "Unsent", [file, file with { Name = "copy.txt" }]);
            using var buffer = new MemoryStream();
            await ComposerDraftExchange.WriteAsync(buffer, original, source, default);
            var bytes = buffer.ToArray();
            var path = Path.Combine(folder.FullName, "draft.lcdraft");
            File.WriteAllBytes(path, bytes);
            Assert.True(await ComposerDraftExchange.IsRegularLocalPackageAsync(path, default));
            await Assert.ThrowsAsync<InvalidDataException>(() => ComposerDraftExchange.ReadAsync(new MemoryStream(bytes), "other", "t", target, default));
            await Assert.ThrowsAsync<EndOfStreamException>(() => ComposerDraftExchange.ReadAsync(new MemoryStream(bytes[..^1]), "p", "t", target, default));
            var changed = bytes.ToArray();
            changed[^1] ^= 0x10;
            await Assert.ThrowsAsync<InvalidDataException>(() => ComposerDraftExchange.ReadAsync(new MemoryStream(changed), "p", "t", target, default));
            using var stopped = new CancellationTokenSource();
            stopped.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ComposerDraftExchange.ReadAsync(new MemoryStream(bytes), "p", "t", target, stopped.Token));
            Assert.False(target.Exists(file));
            var restored = await ComposerDraftExchange.ReadAsync(new MemoryStream(bytes), "p", "t", target, default);
            Assert.Equal(original.Attachments, restored.Attachments);
            Assert.Equal(original.Body, restored.Body);
            var old = DateTime.UtcNow.AddHours(-2);
            File.SetLastWriteTimeUtc(target.PathFor(file), old);
            var written = File.GetLastWriteTimeUtc(target.PathFor(file));
            await ComposerDraftExchange.ReadAsync(new MemoryStream(bytes), "p", "t", target, default);
            Assert.Equal(written, File.GetLastWriteTimeUtc(target.PathFor(file)));
            Assert.Single(Directory.GetFiles(Path.Combine(folder.FullName, "target")));
            File.Delete(source.PathFor(file));
            await Assert.ThrowsAsync<InvalidDataException>(() => ComposerDraftExchange.WriteAsync(new MemoryStream(), original, source, default));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void InsertionRequiresExactDatabaseOwnerAndNeverReplacesOrQueues()
    {
        var folder = Directory.CreateTempSubdirectory("lc-draft-insert-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(folder.FullName, "store.db"));
            var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture", "");
            var thread = store.CreateThread("p", "Project", "Thread", selection);
            Assert.False(store.TryImportEmptyComposerDraft("other", thread.ThreadId, "Unsent", []));
            store.WriteComposerDraft(thread.ThreadId, "other editor");
            Assert.False(store.TryImportEmptyComposerDraft("p", thread.ThreadId, "Unsent", []));
            Assert.Equal("other editor", store.ReadComposerDraft(thread.ThreadId));
            store.WriteComposerDraft(thread.ThreadId, "");
            Assert.True(store.TryImportEmptyComposerDraft("p", thread.ThreadId, "Unsent", []));
            Assert.False(store.TryImportEmptyComposerDraft("p", thread.ThreadId, "Unsent", []));
            Assert.Empty(store.ReadComposerQueue());
            Assert.Empty(Assert.Single(store.ListThreads()).Turns);
        }
        finally { folder.Delete(recursive: true); }
    }
}
