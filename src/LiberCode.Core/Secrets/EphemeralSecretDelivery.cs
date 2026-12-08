using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Core.Secrets;

/// <summary>
/// Ephemeral one-time secret file delivery aligned with T3 Code's `request_secret` (delivery: "file")
/// with strict owner-only (0600) POSIX permissions.
/// </summary>
public sealed class EphemeralSecretDelivery : IDisposable
{
    public string FilePath { get; }

    private EphemeralSecretDelivery(string filePath) => FilePath = filePath;

    public delegate void MemoryConsumer(ReadOnlySpan<byte> utf8);

    /// <summary>Transfers ownership of an ephemeral byte buffer without creating a file.</summary>
    public static MemoryValue TakeMemory(byte[] utf8)
    {
        ArgumentNullException.ThrowIfNull(utf8);
        if (utf8.Length is < 1 or > 64 * 1024)
        {
            CryptographicOperations.ZeroMemory(utf8);
            throw new ArgumentException("Invalid ephemeral secret size.");
        }
        return new MemoryValue(utf8);
    }

    public sealed class MemoryValue : IDisposable
    {
        private byte[]? _bytes;
        internal MemoryValue(byte[] bytes) => _bytes = bytes;
        internal void Deliver(MemoryConsumer consume)
        {
            var bytes = Interlocked.Exchange(ref _bytes, null) ?? throw new ObjectDisposedException(nameof(MemoryValue));
            try { consume(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _bytes, null) is { } bytes) CryptographicOperations.ZeroMemory(bytes);
        }
        public override string ToString() => "[ephemeral secret]";
    }

    public static EphemeralSecretDelivery Create(string secretValue, string? baseDir = null)
    {
        var dir = baseDir ?? Path.Combine(Path.GetTempPath(), "libercode-secrets");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(dir);
        else Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Invalid secret delivery directory.");

        var path = Path.Combine(dir, $"sec-{Guid.NewGuid():N}.secret");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var created = false;
        try
        {
            using var stream = new FileStream(path, options);
            created = true;
            using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(secretValue);
        }
        catch
        {
            if (created)
                try { File.Delete(path); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            throw;
        }
        return new EphemeralSecretDelivery(path);
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                // Best-effort overwrite before delete
                var len = new FileInfo(FilePath).Length;
                if (len > 0)
                    File.WriteAllBytes(FilePath, new byte[len]);
                File.Delete(FilePath);
            }
        }
        catch { }
    }
}
