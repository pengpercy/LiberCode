using System.Text;

namespace LiberCode.Providers;

/// <summary>Credentials are separate from exported provider settings and use the current user's local data directory.</summary>
public sealed class ProviderSecrets(string directory)
{
    public string Read(string id)
    {
        var path = SecretPath(id);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    public void Write(string id, string secret)
    {
        var path = SecretPath(id);
        if (secret.Length == 0)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }

        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var writer = new StreamWriter(new FileStream(temporary, options), new UTF8Encoding(false)))
                writer.Write(secret);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private string SecretPath(string id) => Path.Combine(directory,
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(id))));
}
