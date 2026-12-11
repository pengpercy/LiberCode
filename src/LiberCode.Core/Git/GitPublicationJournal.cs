using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiberCode.Core.Git;

public sealed record GitQuickPublicationReceipt(string Checkout, string Branch, string Commit, string Remote,
    string Endpoint, string Destination, bool Pushed, GitPublicationPullRequestAttempt? PullRequest = null)
{
    public string? PullRemote { get; init; }
    public string? PullReference { get; init; }
    public string? ExplicitPushRemote { get; init; }
}

public sealed record GitPublicationPullRequestAttempt(long RepositoryId, string Repository, string Base, string Head,
    string? ConfirmedUrl = null);

/// <summary>Device-local durable receipts; neither credentials nor drafts are stored.</summary>
public sealed class GitPublicationJournal(string directory)
{
    internal JournalLock? TryLock(GitRollbackExpectation identity, bool create = true)
    {
        if (identity.DirectoryIdentity is not { } physical) return null;
        return TryLockKey(string.Join('\0', "git", identity.CheckoutRoot, physical.Checkout, physical.CommonDirectory,
            physical.WorktreeDirectory, identity.BranchReference), create);
    }

    // Cross-checkouts can push the same hosted branch. Share the create marker
    // so an ambiguous write cannot be repeated through a different checkout.
    internal JournalLock? TryLockPullRequest(long repositoryId, string head, bool create = true) =>
        TryLockKey(string.Join('\0', "pr", repositoryId.ToString(System.Globalization.CultureInfo.InvariantCulture), head), create);

    private JournalLock? TryLockKey(string identity, bool create)
    {
        if (!create && !Directory.Exists(directory)) return null;
        Directory.CreateDirectory(directory);
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return null;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        var path = Path.Combine(directory, key + ".json");
        var mutex = path + ".lock";
        if (File.Exists(mutex) && (File.GetAttributes(mutex) & FileAttributes.ReparsePoint) != 0) return null;
        try { return new(path, new FileStream(mutex, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)); }
        catch (IOException) { return null; }
    }

    internal sealed class JournalLock(string path, FileStream mutex) : IDisposable
    {
        internal GitQuickPublicationReceipt? Read()
        {
            if (!File.Exists(path)) return null;
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).Length is <= 0 or > 32_768)
                throw new IOException("Publication receipt is unavailable.");
            using var input = File.OpenRead(path);
            return JsonSerializer.Deserialize(input, GitPublicationJson.Default.GitQuickPublicationReceipt) ??
                throw new IOException("Publication receipt is unavailable.");
        }

        internal void Write(GitQuickPublicationReceipt receipt)
        {
            var staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, receipt, GitPublicationJson.Default.GitQuickPublicationReceipt);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(staged, path, overwrite: true);
            }
            finally { try { File.Delete(staged); } catch (IOException) { } }
        }

        public void Dispose() => mutex.Dispose();
    }
}

[JsonSerializable(typeof(GitQuickPublicationReceipt))]
internal sealed partial class GitPublicationJson : JsonSerializerContext;
