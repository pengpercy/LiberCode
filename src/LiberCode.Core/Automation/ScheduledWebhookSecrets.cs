using System.Buffers.Text;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Text;

namespace LiberCode.Core.Automation;

/// <summary>Endpoint secrets are independent of SQLite and readable only by the app's OS user.</summary>
public sealed class ScheduledWebhookSecrets(string databasePath)
{
    internal const string DirectorySuffix = ".webhook-secrets";
    private const int SecretByteCount = 32;
    private const int EncodedByteCount = 43;
    private const UnixFileMode DirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode SecretMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private readonly string _directory = Path.GetFullPath(databasePath) + DirectorySuffix;

    /// <summary>Creates a new secret for an unused endpoint ID, never overwriting an existing key.</summary>
    public string Create(string endpointId)
    {
        var path = EndpointPath(endpointId);
        if (!IsSupported) throw new PlatformNotSupportedException("Private scheduled webhook secret storage is unavailable.");
        if (!RequireVault(create: true)) throw new IOException("Private scheduled webhook secret storage is unavailable.");

        Span<byte> entropy = stackalloc byte[SecretByteCount];
        Span<byte> encoded = stackalloc byte[EncodedByteCount];
        RandomNumberGenerator.Fill(entropy);
        var temporary = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
        var created = false;
        try
        {
            if (Base64Url.EncodeToUtf8(entropy, encoded, out var consumed, out var written) != System.Buffers.OperationStatus.Done ||
                consumed != entropy.Length || written != encoded.Length)
                throw new CryptographicException("Unable to encode scheduled webhook secret.");

            using (var output = new FileStream(temporary, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = SecretMode
            }))
            {
                created = true;
                if (!IsPrivateFile(temporary, checkLength: false))
                    throw new IOException("Private scheduled webhook secret storage is unavailable.");
                output.Write(encoded);
                output.Flush(flushToDisk: true);
            }
            // Atomic publication and no replacement: rotation uses a different endpoint ID.
            File.Move(temporary, path, overwrite: false);
            return Encoding.ASCII.GetString(encoded);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(entropy);
            CryptographicOperations.ZeroMemory(encoded);
            if (created && File.Exists(temporary)) File.Delete(temporary);
        }
    }

    /// <summary>Returns no secret when the endpoint is missing, malformed or stored insecurely.</summary>
    public string? Read(string endpointId)
    {
        if (!IsEndpointId(endpointId) || !IsSupported) return null;
        var path = EndpointPath(endpointId);
        Span<byte> encoded = stackalloc byte[EncodedByteCount];
        try
        {
            if (!RequireVault(create: false) || !IsPrivateFile(path, checkLength: true)) return null;
            using var file = File.OpenRead(path);
            if (file.ReadAtLeast(encoded, encoded.Length, throwOnEndOfStream: false) != encoded.Length ||
                file.ReadByte() != -1 || !IsEncodedSecret(encoded))
                return null;

            return Encoding.ASCII.GetString(encoded);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        { return null; }
        finally { CryptographicOperations.ZeroMemory(encoded); }
    }

    /// <summary>Revokes a stored endpoint key without following symlinks or altering insecure storage.</summary>
    public void Delete(string endpointId)
    {
        var path = EndpointPath(endpointId);
        if (!IsSupported) throw new PlatformNotSupportedException("Private scheduled webhook secret storage is unavailable.");
        if (!RequireVault(create: false)) return;
        // Deleting a file never dereferences the leaf; refuses even a dangling link.
        var entry = new FileInfo(path);
        if (entry.LinkTarget is not null || Directory.Exists(path))
            throw new IOException("Private scheduled webhook secret storage is unavailable.");
        if (entry.Exists) File.Delete(path);
    }

    [SupportedOSPlatformGuard("linux")]
    [SupportedOSPlatformGuard("macos")]
    public static bool IsSupported => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    private string EndpointPath(string endpointId) => IsEndpointId(endpointId) ? Path.Combine(_directory, endpointId)
        : throw new ArgumentException("Invalid scheduled webhook endpoint identifier.", nameof(endpointId));

    private static bool IsEndpointId(string value) => value is { Length: 32 } &&
        value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    [UnsupportedOSPlatform("windows")]
    private bool RequireVault(bool create)
    {
        var vault = new DirectoryInfo(_directory);
        // Private leaf protection is not sufficient if an ancestor can be swapped.
        // Sticky shared parents (e.g. /tmp) permit owner-only entry removal.
        for (var parent = vault.Parent; parent is not null; parent = parent.Parent)
        {
            if (!parent.Exists || parent.LinkTarget is not null)
                throw new IOException("Private scheduled webhook secret storage is unavailable.");
            var mode = File.GetUnixFileMode(parent.FullName);
            if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0 && (mode & UnixFileMode.StickyBit) == 0)
                throw new IOException("Private scheduled webhook secret storage is unavailable.");
        }

        if (vault.LinkTarget is not null || File.Exists(vault.FullName))
            throw new IOException("Private scheduled webhook secret storage is unavailable.");
        if (!vault.Exists)
        {
            if (!create) return false;
            Directory.CreateDirectory(vault.FullName, DirectoryMode);
            vault.Refresh();
        }

        if (!vault.Exists || vault.LinkTarget is not null || File.GetUnixFileMode(vault.FullName) != DirectoryMode)
            throw new IOException("Private scheduled webhook secret storage is unavailable.");

        return true;
    }

    [UnsupportedOSPlatform("windows")]
    private static bool IsPrivateFile(string path, bool checkLength)
    {
        var file = new FileInfo(path);
        return file.Exists && file.LinkTarget is null &&
            File.GetUnixFileMode(path) == SecretMode && (!checkLength || file.Length == EncodedByteCount);
    }

    private static bool IsEncodedSecret(ReadOnlySpan<byte> text)
    {
        foreach (var value in text)
            if (value is not (>= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or
                >= (byte)'0' and <= (byte)'9' or (byte)'_' or (byte)'-')) return false;
        Span<byte> decoded = stackalloc byte[SecretByteCount];
        try
        {
            return Base64Url.DecodeFromUtf8(text, decoded, out var consumed, out var written) == System.Buffers.OperationStatus.Done &&
                consumed == text.Length && written == decoded.Length;
        }
        finally { CryptographicOperations.ZeroMemory(decoded); }
    }
}
