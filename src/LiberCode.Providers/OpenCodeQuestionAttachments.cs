using System.Text.Json;

namespace LiberCode.Providers;

public sealed record ProviderQuestionAttachment(Guid Id, string Name, long Size);

/// <summary>One pending owned-local OpenCode question; only picked bytes enter this store.</summary>
internal sealed class OpenCodeQuestionAttachments(string root)
{
    internal const int MaximumFiles = 4;
    internal const int MaximumBytes = 8 * 1024 * 1024;
    private readonly string _directory = Path.Combine(root, Guid.NewGuid().ToString("N"));

    internal sealed record Snapshot(string QuestionId, ProviderQuestionAttachment Display, string Path)
    {
        internal string Reference => $"Attached file {Quote(Display.Name)}: {Quote(Path)}";

        private static string Quote(string value) => "\"" + JsonEncodedText.Encode(value,
            System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping) + "\"";
    }

    internal async Task<Snapshot> ImportAsync(string questionId, string name, Stream input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name.Any(char.IsControl) ||
            name.IndexOfAny(['/', '\\']) >= 0)
            throw new InvalidDataException("Invalid attachment filename.");
        if (!Path.IsPathFullyQualified(root)) throw new InvalidDataException("Invalid attachment storage.");
        if (input.CanSeek && input.Length - input.Position > MaximumBytes)
            throw new InvalidDataException("Attachment is too large.");

        const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(root);
        else Directory.CreateDirectory(root, privateDirectory);
        if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("Invalid attachment storage.");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(_directory);
        else Directory.CreateDirectory(_directory, privateDirectory);
        if (File.GetAttributes(_directory).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("Invalid attachment storage.");

        var id = Guid.NewGuid();
        var extension = System.IO.Path.GetExtension(name);
        if (extension.Length > 12 || extension.Skip(1).Any(character => !char.IsAsciiLetterOrDigit(character))) extension = "";
        var path = Path.Combine(_directory, id.ToString("N") + extension);
        long size = 0;
        var owned = false;
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var output = new FileStream(path, options))
            {
                owned = true;
                var buffer = new byte[64 * 1024];
                while (await input.ReadAsync(buffer, ct).ConfigureAwait(false) is > 0 and var count)
                {
                    size += count;
                    if (size > MaximumBytes) throw new InvalidDataException("Attachment is too large.");
                    await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                }
                if (size == 0) throw new InvalidDataException("Attachment is empty.");
            }
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead);
            ct.ThrowIfCancellationRequested();
            return new(questionId, new(id, name, size), path);
        }
        catch
        {
            if (owned) Remove(path);
            throw;
        }
    }

    internal void Remove(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        try { Directory.Delete(_directory, recursive: false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
