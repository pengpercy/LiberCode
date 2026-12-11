using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Git;

public sealed record GitCloneProgress(string Stage, int? Percent, string? Detail);
public sealed record GitProjectCloneResult(string? Directory, string? Error);

/// <summary>Streams a single explicit clone into owned staging, then promotes it to a new destination.</summary>
public static class GitProjectClone
{
    public static async Task<GitProjectCloneResult> RunAsync(string source, string destination,
        IProgress<GitCloneProgress> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string? parent;
        try
        {
            if (!TrySource(source, out source, out var local) || !IsLocalAbsolute(destination))
                return new(null, "请输入本地 Git 仓库路径或不含凭据的 HTTPS 地址，以及新的本地目标文件夹。");
            destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
            parent = Path.GetDirectoryName(destination);
            if (parent is null || !Directory.Exists(parent) || Exists(destination))
                return new(null, "请选择尚不存在的目标文件夹，且其父文件夹必须已存在。");

            var id = Guid.NewGuid().ToString("N");
            var stage = Path.Combine(parent, ".libercode-clone-" + id);
            if (!GitCloneDirectories.TryCreateStage(stage)) return new(null, "无法准备克隆目标。");
            var marker = Path.Combine(stage, "owner");
            await using (var ownership = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await ownership.WriteAsync(Encoding.ASCII.GetBytes(id), CancellationToken.None);
            var temporaryCheckout = Path.Combine(stage, "checkout");
            try
            {
                token.ThrowIfCancellationRequested();
                var parser = new GitCloneOutput(source, destination, temporaryCheckout);
                var start = new ProcessStartInfo("git")
                {
                    WorkingDirectory = stage, UseShellExecute = false, RedirectStandardError = true,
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
                if (!Directory.Exists(Path.Combine(temporaryCheckout, ".git")) || Exists(destination))
                    return new(null, "无法准备克隆目标。");
                token.ThrowIfCancellationRequested();
                return GitCloneDirectories.TryPromoteNewCheckout(temporaryCheckout, destination)
                    ? new(destination, null) : new(null, "无法准备克隆目标。");
            }
            finally { DeleteOwnedStage(stage, marker, id); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return new(null, "无法准备克隆目标。");
        }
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

    private static void DeleteOwnedStage(string stage, string marker, string id)
    {
        try
        {
            if ((File.GetAttributes(stage) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0 ||
                new FileInfo(marker).Length != id.Length || File.ReadAllText(marker) != id) return;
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
