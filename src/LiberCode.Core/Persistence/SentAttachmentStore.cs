using LiberCode.Contracts;

namespace LiberCode.Core.Persistence;

/// <summary>Publishes a verified draft snapshot into the private sent-attachment store.</summary>
public static class SentAttachmentStore
{
    public static async Task<MessageAttachment> PersistAsync(string root, ComposerQueueAttachment item,
        Stream source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // The digest-to-path guard is shared with the durable queue store.
        var folder = new ComposerQueueFiles(root).PathFor(item);
        var basename = Path.GetFileName(item.Name.Replace('\\', '/'));
        var invalid = Path.GetInvalidFileNameChars();
        var safeName = string.Concat(basename.Select(character =>
            character is ',' or ':' or '"' || char.IsControl(character) || invalid.Contains(character) ? '_' : character));
        if (safeName is "" or "." or "..") safeName = "attachment";
        var path = Path.Combine(folder, safeName);

        CreatePlainDirectory(root);
        CreatePlainDirectory(folder);
        EnsureNoSpecialDestination(path);
        var staging = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            // Do not trust an existing filename, nor even an equal byte count.
            // Stage exactly the agreed bytes before replacing anything.
            await ComposerQueueFiles.CopyVerifiedAsync(item, source, staging, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            EnsureNoSpecialDestination(path);
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(staging); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return new(item.Name, item.MimeType, path);
    }

    private static void CreatePlainDirectory(string directory)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if ((File.GetAttributes(directory) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.Directory)
            throw new IOException("The sent attachment store must be a regular local directory.");
    }

    private static void EnsureNoSpecialDestination(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new IOException("The sent attachment destination is not a regular file.");
        }
        catch (FileNotFoundException) { }
    }
}
