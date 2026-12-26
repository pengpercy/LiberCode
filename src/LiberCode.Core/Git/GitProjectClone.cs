using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Git;

public sealed record GitCloneProgress(string Stage, int? Percent, string? Detail);
public sealed record GitProjectCloneResult(string? Directory, string? Error);

/// <summary>Streams a single explicit clone into owned staging, then promotes it to a new destination.</summary>
public static class GitProjectClone
{
    // A suggestion for explicit review in Add Project, not a new source accepted by RunAsync.
    public static string? ExpandGitHubShorthand(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var value = input.Trim();
        var slash = value.IndexOf('/');
        if (slash is < 1 or > 39 || !char.IsAsciiLetterOrDigit(value[0])) return null;
        foreach (var ch in value.AsSpan(1, slash - 1))
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '-') return null;

        var repository = value.AsSpan(slash + 1);
        var hasSuffix = value.EndsWith(".git", StringComparison.Ordinal);
        if (hasSuffix) repository = repository[..^4];
        if (repository.IsEmpty || repository is "." or "..") return null;
        foreach (var ch in repository)
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-')) return null;
        return "https://github.com/" + value + (hasSuffix ? "" : ".git");
    }

    // Known browser routes are suggestions for explicit review, not new
    // sources, credentials or schemes accepted by the clone process.
    public static string? SuggestRepositoryUrlFromBrowser(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var value = input.Trim();
        const string scheme = "https://";
        // Admit the literal browser route, not a path that Uri may turn into
        // one by normalizing a dot segment, an escape or a backslash.
        if (!value.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) ||
            value.Contains('%') || value.Contains((char)0x5c))
            return null;
        var pathStart = value.IndexOf('/', scheme.Length);
        if (pathStart < 0) return null;
        var rawPath = value[pathStart..];
        if (!TrySource(value, out var normalized, out var local) || local ||
            !Uri.TryCreate(normalized, UriKind.Absolute, out var url) ||
            !string.Equals(url.AbsolutePath, rawPath, StringComparison.Ordinal) ||
            rawPath.Contains("//", StringComparison.Ordinal))
            return null;

        var segments = rawPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        int repositoryEnd;
        if (url.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            if (segments.Length < 4 || segments[2] is not ("tree" or "blob")) return null;
            repositoryEnd = 2;
        }
        else if (url.Host.Equals("gitlab.com", StringComparison.OrdinalIgnoreCase))
        {
            repositoryEnd = Array.IndexOf(segments, "-");
            if (repositoryEnd < 2 || repositoryEnd + 2 >= segments.Length ||
                segments[repositoryEnd + 1] is not ("tree" or "blob")) return null;
        }
        else return null;

        var repository = segments[..repositoryEnd];
        if (repository.Any(segment => segment.Length is < 1 or > 128 || segment is "." or ".." ||
            segment.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-')))) return null;
        var path = string.Join('/', repository);
        return "https://" + url.Host + "/" + path +
            (path.EndsWith(".git", StringComparison.Ordinal) ? "" : ".git");
    }

    // A literal Azure SCP address is only an editable HTTPS suggestion. It
    // does not authorize SSH, credentials, arbitrary endpoint rewrites or Git.
    public static string? SuggestHttpsFromAzureScp(string? input)
    {
        const string prefix = "git@ssh.dev.azure.com:v3/";
        if (input is null || input.Length > prefix.Length + 3 * 128 + 2 ||
            !input.StartsWith(prefix, StringComparison.Ordinal)) return null;

        var segments = input[prefix.Length..].Split('/');
        if (segments.Length != 3 || segments.Any(segment =>
            segment.Length is < 1 or > 128 || !char.IsAsciiLetterOrDigit(segment[0]) ||
            segment[^1] == '.' || segment.Any(ch => !char.IsAsciiLetterOrDigit(ch) &&
                ch is not ('.' or '_' or '-')))) return null;

        var suggestion = $"https://dev.azure.com/{segments[0]}/{segments[1]}/_git/{segments[2]}";
        return TrySource(suggestion, out var source, out var local) && !local &&
            string.Equals(source, suggestion, StringComparison.Ordinal) ? suggestion : null;
    }

    // A lexical, editable destination suggestion only. This never opens the
    // repository, creates a directory or changes RunAsync's destination policy.
    public static string? SuggestPickedDestination(string? input, string? pickedFolder)
    {
        if (string.IsNullOrWhiteSpace(input) || string.IsNullOrEmpty(pickedFolder)) return null;
        try
        {
            var value = ExpandGitHubShorthand(input) ?? SuggestRepositoryUrlFromBrowser(input) ?? input.Trim();
            if (!TrySource(value, out var normalized, out var local) || !IsLocalAbsolute(pickedFolder)) return null;
            var leaf = local ? Path.GetFileName(Path.TrimEndingDirectorySeparator(normalized)) :
                Path.GetFileName(new Uri(normalized, UriKind.Absolute).AbsolutePath.TrimEnd('/'));
            if (leaf.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) leaf = leaf[..^4];
            // A local path already admitted by TrySource can carry literal # or interior
            // spaces in its ordinary leaf. This is not URL decoding or a new clone source.
            // Apply the same ordinary-name rule as PlanDestination for the newly admitted slice.
            var extraLocalCharacters = local && (leaf.Contains('#') || leaf.Contains(' '));
            if (leaf.Length is < 1 or > 128 || !char.IsAsciiLetterOrDigit(leaf[0]) || leaf[^1] == '.' ||
                leaf.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('.' or '_' or '-') &&
                    !(extraLocalCharacters && ch is ('#' or ' '))) ||
                extraLocalCharacters && (!WorkspaceTextCreate.OrdinaryName(leaf) || WorkspaceTextCreate.ReservedGitName(leaf)))
                return null;
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pickedFolder));
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(Path.GetFileName(folder), leaf, comparison)
                ? folder + Path.DirectorySeparatorChar
                : Path.Combine(folder, leaf);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or FormatException)
        {
            return null;
        }
    }

    public static async Task<GitProjectCloneResult> RunAsync(string source, string destination,
        IProgress<GitCloneProgress> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!TrySource(source, out source, out var local) || !IsLocalAbsolute(destination))
                return new(null, "请输入本地 Git 仓库路径或不含凭据的 HTTPS 地址，以及新的本地目标文件夹。");
            if (PlanDestination(destination) is not { } plan)
                return new(null, "请选择尚不存在的本地目标文件夹。");

            // A pane-local busy flag cannot prevent another pane from cloning the
            // same destination. Compare already-normalized publication roots:
            // the first missing component is what promotion atomically publishes.
            using var reservation = CloneReservation.TryAcquire(plan.PublishRoot);
            if (reservation is null)
                return new(null, "目标文件夹正在克隆，请等待当前克隆完成。");
            // A previous owner may have promoted while this request was planning.
            if (Exists(plan.PublishRoot))
                return new(null, "请选择尚不存在的本地目标文件夹。");

            var id = Guid.NewGuid().ToString("N");
            var stage = Path.Combine(plan.Parent, ".libercode-clone-" + id);
            if (!GitCloneDirectories.TryCreateStage(stage) || !PlainRoute(stage))
                return new(null, "无法准备克隆目标。");
            var marker = Path.Combine(stage, "owner");
            await using (var ownership = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await ownership.WriteAsync(Encoding.ASCII.GetBytes(id), CancellationToken.None);
            try
            {
                // Only the first missing component is published. Its entire subtree stays
                // private until clone succeeds; no public parent is ever rolled back.
                var stagedRoot = Path.Combine(stage, "checkout");
                var temporaryCheckout = stagedRoot;
                foreach (var segment in plan.Below)
                {
                    token.ThrowIfCancellationRequested();
                    if (!PlainRoute(Path.GetDirectoryName(temporaryCheckout)!) ||
                        !GitCloneDirectories.TryCreateStage(temporaryCheckout))
                        return new(null, "无法准备克隆目标。");
                    temporaryCheckout = Path.Combine(temporaryCheckout, segment);
                }
                var workingDirectory = Path.GetDirectoryName(temporaryCheckout)!;
                if (!OwnsStage(marker, id) || !PlainRoute(workingDirectory) ||
                    Exists(temporaryCheckout) || Exists(plan.PublishRoot))
                    return new(null, "无法准备克隆目标。");
                token.ThrowIfCancellationRequested();
                var parser = new GitCloneOutput(source, destination, temporaryCheckout, workingDirectory, stage);
                var start = new ProcessStartInfo("git")
                {
                    WorkingDirectory = workingDirectory, UseShellExecute = false, RedirectStandardError = true,
                    RedirectStandardOutput = true, CreateNoWindow = true
                };
                foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                    start.Environment.Remove(key);
                start.Environment["LC_ALL"] = "C";
                start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
                start.Environment["GIT_TERMINAL_PROMPT"] = "0";
                start.Environment["GIT_ALLOW_PROTOCOL"] = local ? "file" : "https";
                foreach (var arg in new[] { "-c", "credential.helper=", "-c", "http.followRedirects=false",
                    "clone", "--progress", "--no-local", "--no-hardlinks", "--no-recurse-submodules", "--template=", "--",
                    source, temporaryCheckout })
                    start.ArgumentList.Add(arg);

                using var process = Process.Start(start);
                if (process is null) return new(null, "无法启动 git。");
                using var stop = token.Register(() => Kill(process));
                var stderr = DrainProgressAsync(process.StandardError, parser, progress);
                var stdout = DrainProgressAsync(process.StandardOutput, null, null);
                await Task.WhenAll(process.WaitForExitAsync(), stdout, stderr).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0)
                    return new(null, parser.Error ?? $"Git clone failed (exit {process.ExitCode}).");
                if (!OwnsStage(marker, id) || !PlainRoute(Path.Combine(temporaryCheckout, ".git")) ||
                    Exists(plan.PublishRoot))
                    return new(null, "无法准备克隆目标。");
                token.ThrowIfCancellationRequested();
                return GitCloneDirectories.TryPromoteNewCheckout(stagedRoot, plan.PublishRoot)
                    ? new(plan.Destination, null) : new(null, "无法准备克隆目标。");
            }
            finally { DeleteOwnedStage(stage, marker, id); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return new(null, "无法准备克隆目标。");
        }
    }

    // Process-local only. No new filesystem identity or cross-process lease:
    // all existing no-overwrite and no-link admission/promotion checks remain.
    private sealed class CloneReservation(string publishRoot) : IDisposable
    {
        private static readonly object Gate = new();
        private static readonly List<CloneReservation> Active = [];
        private readonly string _publishRoot = publishRoot;

        public static CloneReservation? TryAcquire(string root)
        {
            lock (Gate)
            {
                if (Active.Any(owner => Overlaps(owner._publishRoot, root))) return null;
                var reservation = new CloneReservation(root);
                Active.Add(reservation);
                return reservation;
            }
        }

        private static bool Overlaps(string left, string right)
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return string.Equals(left, right, comparison) ||
                left.StartsWith(right + Path.DirectorySeparatorChar, comparison) ||
                right.StartsWith(left + Path.DirectorySeparatorChar, comparison);
        }

        public void Dispose()
        {
            // Keep the exact receipt through process exit and owned-stage cleanup.
            // A repeated disposal cannot retire a later operation at the same path.
            lock (Gate) Active.Remove(this);
        }
    }

    private sealed record ClonePlan(string Destination, string Parent, string PublishRoot, string[] Below);

    // This route is for the absolute destination explicitly submitted in Add Project,
    // never a repository name, provider-supplied path or suggested checkout.
    private static ClonePlan? PlanDestination(string destination)
    {
        var root = Path.GetPathRoot(destination)!;
        if (OperatingSystem.IsWindows() && (root.Length != 3 || root[1] != ':')) return null;
        var names = destination[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        if (names.Length is 0 or > 128 || names.Any(name => !WorkspaceTextCreate.OrdinaryName(name))) return null;

        destination = Path.TrimEndingDirectorySeparator(LocalMediaPreviewSource.CanonicalMediaPath(destination));
        if (!LocalPdfPreviewSource.IsLocalMount(destination)) return null;
        var parent = Path.GetPathRoot(destination)!;
        if (!PlainDirectory(parent)) return null;
        var parts = destination[parent.Length..].Split(Path.DirectorySeparatorChar);
        for (var i = 0; i < parts.Length; i++)
        {
            var next = Path.Combine(parent, parts[i]);
            if (!Exists(next))
                return parts.Length - i <= 32 && PlainRoute(parent)
                    ? new(destination, parent, next, parts[(i + 1)..]) : null;
            if (!PlainDirectory(next)) return null;
            parent = next;
        }
        return null; // Even an existing empty destination belongs to the user.
    }

    private static bool PlainDirectory(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint))
            == FileAttributes.Directory;

    private static bool PlainRoute(string path)
    {
        var parent = Path.GetPathRoot(path)!;
        if (!PlainDirectory(parent)) return false;
        foreach (var part in path[parent.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            parent = Path.Combine(parent, part);
            if (!PlainDirectory(parent)) return false;
        }
        return true;
    }

    private static bool TrySource(string input, out string source, out bool local)
    {
        source = input;
        local = IsLocalAbsolute(input);
        if (local) { source = Path.GetFullPath(input); return true; }
        return Uri.TryCreate(input, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps && url.Host.Length > 0 &&
            url.IsDefaultPort && url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 &&
            url.AbsolutePath.Length > 1 && !input.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch));
    }

    private static bool IsLocalAbsolute(string path) => Path.IsPathFullyQualified(path) &&
        !path.StartsWith("//", StringComparison.Ordinal) && !path.StartsWith(@"\\", StringComparison.Ordinal) &&
        !path.Any(char.IsControl);

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private static bool OwnsStage(string marker, string id) =>
        LocalPdfPreviewSource.HasOrdinaryComponents(marker) &&
        new FileInfo(marker).Length == id.Length && File.ReadAllText(marker) == id;

    private static void DeleteOwnedStage(string stage, string marker, string id)
    {
        try
        {
            if (!OwnsStage(marker, id)) return;
            Directory.Delete(stage, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static async Task DrainProgressAsync(StreamReader reader, GitCloneOutput? parser, IProgress<GitCloneProgress>? progress)
    {
        var buffer = new char[2048];
        var line = new StringBuilder();
        var oversized = false;
        while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) is var read && read != 0)
        {
            if (parser is null) continue;
            for (var i = 0; i < read; i++)
            {
                var ch = buffer[i];
                if (ch is '\r' or '\n')
                {
                    Flush();
                    continue;
                }
                if (line.Length >= 4096) oversized = true;
                else line.Append(ch);
            }
        }
        Flush();

        void Flush()
        {
            if (!oversized && line.Length > 0 && parser?.Accept(line.ToString()) is { } value)
                progress?.Report(value);
            line.Clear();
            oversized = false;
        }
    }
}

internal sealed partial class GitCloneOutput(params string[] privatePaths)
{
    private readonly List<string> _errors = [];
    public string? Error => _errors.Count == 0 ? null : string.Join(' ', _errors);

    public GitCloneProgress? Accept(string line)
    {
        line = line.Trim();
        var fromRemote = line.StartsWith("remote: ", StringComparison.Ordinal);
        if (fromRemote) line = line["remote: ".Length..];
        if (line.StartsWith("Enumerating objects:", StringComparison.Ordinal))
            return new("counting", null, null);
        if (Receiving().Match(line) is { Success: true } progress &&
            int.TryParse(progress.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var percent) &&
            percent is >= 0 and <= 100)
        {
            var detail = progress.Groups[2].Value.Trim().TrimEnd('.');
            if (detail.EndsWith(", done", StringComparison.Ordinal)) detail = detail[..^6];
            return new("receiving", percent, TransferDetail().IsMatch(detail) ? detail : null);
        }
        if (!fromRemote && _errors.Count < 4 && (line.StartsWith("fatal: ", StringComparison.Ordinal) || line.StartsWith("error: ", StringComparison.Ordinal)))
        {
            line = Url().Replace(line, match =>
            {
                var url = match.Value;
                var boundary = url.IndexOf("://", StringComparison.Ordinal) + 3;
                var end = url.IndexOfAny(['/', '?', '#'], boundary);
                if (end < 0) end = url.Length;
                var at = url.LastIndexOf('@', end - 1, end - boundary);
                var decoration = url.IndexOfAny(['?', '#'], end);
                return url[..boundary] + url[(at < boundary ? boundary : at + 1)..(decoration < 0 ? url.Length : decoration)];
            });
            foreach (var path in privatePaths.Where(path => path.Length > 0))
                line = line.Replace(path, "[path]", StringComparison.Ordinal);
            line = string.Concat(line.Where(ch => !char.IsControl(ch)));
            if (line.Length > 0 && !_errors.Contains(line, StringComparer.Ordinal)) _errors.Add(line);
        }
        return null;
    }

    [GeneratedRegex(@"^Receiving objects:\s+(\d{1,3})%\s+\([^)]*\)(?:,\s*(.*))?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Receiving();
    [GeneratedRegex(@"^\d+(?:\.\d+)?\s+(?:bytes|[KMG]iB)(?:\s+\|\s+\d+(?:\.\d+)?\s+(?:bytes|[KMG]iB)/s)?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex TransferDetail();
    [GeneratedRegex("""https?://[^\s'"]+""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Url();
}
