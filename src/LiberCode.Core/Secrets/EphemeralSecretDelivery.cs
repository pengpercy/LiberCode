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

    public static EphemeralSecretDelivery Create(string secretValue, string? baseDir = null)
    {
        var dir = baseDir ?? Path.Combine(Path.GetTempPath(), "libercode-secrets");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"sec-{Guid.NewGuid():N}.secret");

        File.WriteAllText(path, secretValue, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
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
