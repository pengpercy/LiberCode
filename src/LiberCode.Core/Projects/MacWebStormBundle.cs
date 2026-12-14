using System.Diagnostics;
using System.Globalization;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Projects;

/// <summary>Only an explicitly selected, versioned bundle in the local user's Applications directory.</summary>
public sealed class MacWebStormBundle
{
    private readonly record struct Stamp(string Identity, long Length, DateTime Modified);
    private readonly Stamp _stamp;
    private readonly string _executable;

    private MacWebStormBundle(string executable, Stamp stamp) => (_executable, _stamp) = (executable, stamp);

    public static async Task<MacWebStormBundle?> DiscoverAsync(string home, CancellationToken token)
    {
        if (OperatingSystem.IsWindows() || !PlainFolder(home)) return null;
        var applications = Path.Combine(home, "Applications");
        if (!PlainFolder(applications)) return null;

        // One level only. Don't launch an untrusted PATH command to identify the product.
        var entries = Directory.EnumerateFileSystemEntries(applications).Take(257).ToArray();
        if (entries.Length > 256) return null;
        var candidates = entries.Select(path => (Path: path, Version: BundleVersion(Path.GetFileName(path))))
            .Where(item => item.Version is not null).OrderByDescending(item => item.Version);
        foreach (var candidate in candidates.Take(8))
        {
            token.ThrowIfCancellationRequested();
            var executable = Path.Combine(candidate.Path, "Contents", "MacOS", "webstorm");
            if (await InspectAsync(executable, token).ConfigureAwait(false) is { } stamp)
                return new(executable, stamp);
        }
        return null;
    }

    private static Version? BundleVersion(string name)
    {
        if (!name.StartsWith("WebStorm ", StringComparison.Ordinal) || !name.EndsWith(".app", StringComparison.Ordinal) ||
            name.Length > 28) return null;
        var number = name["WebStorm ".Length..^4];
        return Version.TryParse(number, out var version) && version.Major is >= 2000 and < 2100 &&
            version.Minor > 0 && version.Revision < 0 && version.ToString() == number ? version : null;
    }

    private static bool PlainFolder(string directory)
    {
        if (!directory.StartsWith('/') || directory.StartsWith("//", StringComparison.Ordinal) ||
            directory.Any(char.IsControl) || Path.GetFullPath(directory) != directory ||
            !LocalPdfPreviewSource.IsLocalMount(directory)) return false;
        var cursor = "/";
        foreach (var part in directory[1..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            cursor = Path.Combine(cursor, part);
            const FileAttributes mask = FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint;
            if ((File.GetAttributes(cursor) & mask) != FileAttributes.Directory) return false;
        }
        return directory != "/";
    }

    private static async Task<Stamp?> InspectAsync(string path, CancellationToken token)
    {
        try
        {
            if (OperatingSystem.IsWindows() || !LocalPdfPreviewSource.IsLocalMount(path) ||
                !LocalPdfPreviewSource.HasOrdinaryComponents(path) ||
                await LocalPdfPreviewSource.ReadRegularIdentityAsync(path, token).ConfigureAwait(false) is not { } identity ||
                !LocalPdfPreviewSource.HasOrdinaryComponents(path)) return null;
            // MacOS, Contents, bundle, Applications, home. Don't trust a shared writable install.
            var parent = Path.GetDirectoryName(path);
            for (var depth = 0; depth < 5; depth++)
            {
                if (parent is null || (File.GetUnixFileMode(parent) &
                    (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0) return null;
                parent = Path.GetDirectoryName(parent);
            }
            var mode = File.GetUnixFileMode(path);
            if (!mode.HasFlag(UnixFileMode.UserExecute) ||
                (mode & (UnixFileMode.OtherWrite | UnixFileMode.GroupWrite | UnixFileMode.SetUser | UnixFileMode.SetGroup)) != 0)
                return null;
            var file = new FileInfo(path);
            return file.Length > 0 ? new Stamp(identity, file.Length, file.LastWriteTimeUtc) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    public async Task<ProcessStartInfo?> PrepareAsync(string project, string? file, int? line, int? column,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!PlainFolder(project) || ProjectWorkspace.ContainsFolder(project, _executable) ||
            line is <= 0 || column is <= 0 || column.HasValue && !line.HasValue || file is null && line.HasValue)
            return null;
        if (file is not null && (!Path.IsPathFullyQualified(file) || Path.GetFullPath(file) != file ||
            await WorkspaceFilePreviewRoute.VerifyRegularFileAsync(file, project, [project], token)
                .ConfigureAwait(false) is null)) return null;
        if (await InspectAsync(_executable, token).ConfigureAwait(false) != _stamp ||
            !PlainFolder(project) || file is not null && !LocalPdfPreviewSource.HasOrdinaryComponents(file))
            return null;

        var start = new ProcessStartInfo(_executable) { UseShellExecute = false };
        start.ArgumentList.Add(project);
        if (line is { } row)
        {
            start.ArgumentList.Add("--line");
            start.ArgumentList.Add(row.ToString(CultureInfo.InvariantCulture));
            if (column is { } col)
            {
                start.ArgumentList.Add("--column");
                start.ArgumentList.Add((col - 1).ToString(CultureInfo.InvariantCulture));
            }
        }
        if (file is not null) start.ArgumentList.Add(file);
        return start;
    }
}
