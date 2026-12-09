using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

/// <summary>A Pi-native JSONL session restricted to this app owner, launch and workspace.</summary>
internal sealed record PiSessionRoute(string Directory, string Workspace, string? NativeId, string? File)
{
    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static async Task<PiSessionRoute?> OpenAsync(ProviderTurnRequest request, CancellationToken token)
    {
        if (request.Launch?.Remote is not null ||
            request.SessionDirectory is not { Length: > 0 } storage ||
            request.PiSessionScope is not { Length: > 0 and <= 160 } scope ||
            request.ConversationOwnerId is not { Length: > 0 and <= 200 } owner ||
            !Path.IsPathFullyQualified(storage) || !Path.IsPathFullyQualified(request.WorkingDirectory))
            return null;
        try
        {
            var workspace = Normalize(request.WorkingDirectory);
            // The app's scope includes credential/routing configuration. Add
            // owner and workspace again at the storage boundary; a borrowed
            // ID alone never authorizes opening another conversation's file.
            if (owner.Contains('\0') || scope.Contains('\0') || !System.IO.Directory.Exists(workspace)) return null;
            var root = Normalize(storage);
            var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"libercode.pi.session.v1\0{owner}\0{scope}\0{workspace}")));
            var bucket = Path.Combine(root, name);
            if (request.ResumeSessionId is not { } resume)
            {
                if (request.RequireExactResume || !EnsureDirectory(root) || !EnsureDirectory(bucket)) return null;
                return new(bucket, workspace, null, null);
            }
            if (!Guid.TryParseExact(resume, "D", out _) || !OrdinaryDirectory(root) || !OrdinaryDirectory(bucket))
                return null;
            var files = System.IO.Directory.EnumerateFiles(bucket, "*_" + resume + ".jsonl", SearchOption.TopDirectoryOnly)
                .Take(2).ToArray();
            if (files.Length != 1) return null;
            var route = new PiSessionRoute(bucket, workspace, resume, files[0]);
            return await route.MatchesPersistedFileAsync(resume, files[0], token) ? route : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public FileStream? Acquire()
    {
        var path = Path.Combine(Directory, ".lease");
        try
        {
            if (!OrdinaryDirectory(Directory) || new FileInfo(path).LinkTarget is not null) return null;
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    public (string Id, string File)? ReadStateTarget(JsonElement state)
    {
        try
        {
            var id = state.Text("sessionId");
            var file = state.Text("sessionFile");
            if (!Guid.TryParseExact(id, "D", out _) || file is null || !Path.IsPathFullyQualified(file)) return null;
            var full = Normalize(file);
            return IsOwnedPath(id, full) ? (id, full) : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException) { return null; }
    }

    public async Task<(string Id, string File)?> ReadStateIdentityAsync(JsonElement state, CancellationToken token) =>
        ReadStateTarget(state) is { } actual && await MatchesPersistedFileAsync(actual.Id, actual.File, token)
            ? actual : null;

    public bool MatchesRequested((string Id, string File)? actual) =>
        actual is { } item && item.Id == NativeId && string.Equals(item.File, File, PathComparison);

    private async Task<bool> MatchesPersistedFileAsync(string id, string file, CancellationToken token)
    {
        try
        {
            var full = Normalize(file);
            if (!IsOwnedPath(id, full) || !OrdinaryDirectory(Directory))
                return false;
            var info = new FileInfo(full);
            if (!info.Exists || info.LinkTarget is not null ||
                (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                return false;
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            var head = await new ProviderStartupFrameReader(reader, 32 * 1024).ReadStartupLineAsync(token);
            if (head is null) return false;
            using var json = JsonDocument.Parse(head);
            var record = json.RootElement;
            return record.Text("type") == "session" && record.Text("id") == id &&
                record.Text("cwd") is { } cwd && Path.IsPathFullyQualified(cwd) &&
                string.Equals(Normalize(cwd), Workspace, PathComparison);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private bool IsOwnedPath(string id, string full) =>
        string.Equals(Path.GetDirectoryName(full), Directory, PathComparison) &&
        Path.GetFileName(full).EndsWith("_" + id + ".jsonl", StringComparison.Ordinal);

    private static bool EnsureDirectory(string path)
    {
        if (System.IO.Directory.Exists(path)) return OrdinaryDirectory(path);
        if (OperatingSystem.IsWindows()) System.IO.Directory.CreateDirectory(path);
        else System.IO.Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return OrdinaryDirectory(path);
    }

    private static bool OrdinaryDirectory(string path) => new DirectoryInfo(path) is { Exists: true, LinkTarget: null } info &&
        (info.Attributes & FileAttributes.ReparsePoint) == 0;

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}

public sealed partial class ProviderSetup
{
    public string PiSessionStorageRoot() => Path.Combine(dataDirectory, "pi-sessions");
}
