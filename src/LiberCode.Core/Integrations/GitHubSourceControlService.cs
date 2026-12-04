using LiberCode.Core.Projects;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Integrations;

public sealed record PullRequestSummary(int Number, string Title, string State, string Url, string HeadRefName);
public sealed record IssueSummary(int Number, string Title, string State, string Url);

/// <summary>
/// Zero-reflection GitHub CLI (gh) integration for Pull Requests & Issues.
/// </summary>
public sealed class GitHubSourceControlService(ProjectMachine? machine = null)
{
    private readonly ProjectMachine _machine = machine ?? ProjectMachine.Local;
    private static readonly Regex FetchRemoteLine = new(@"^\S+\s+(.+?)\s+\(fetch\)(?:\s+\[[^\]]+\])?$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public async Task<IReadOnlyList<PullRequestSummary>> ListOpenPullRequestsAsync(string workingDirectory, CancellationToken ct = default)
        => (await GetOpenPullRequestsAsync(workingDirectory, ct)).Items;

    public async Task<IReadOnlyList<IssueSummary>> ListOpenIssuesAsync(string workingDirectory, CancellationToken ct = default)
        => (await GetOpenIssuesAsync(workingDirectory, ct)).Items;

    public async Task<(IReadOnlyList<PullRequestSummary> Items, string? Error)> GetOpenPullRequestsAsync(
        string workingDirectory, CancellationToken ct = default)
    {
        if (await UnsupportedFetchHostAsync(workingDirectory, ct) is { } unsupported)
            return ([], unsupported);
        var (stdout, error) = await RunGhAsync(workingDirectory,
            ["pr", "list", "--state", "open", "--json", "number,title,state,url,headRefName", "--limit", "20"], ct);
        return (error is null ? ParsePullRequestsJson(stdout) : [], error);
    }

    public async Task<(IReadOnlyList<IssueSummary> Items, string? Error)> GetOpenIssuesAsync(
        string workingDirectory, CancellationToken ct = default)
    {
        if (await UnsupportedFetchHostAsync(workingDirectory, ct) is { } unsupported)
            return ([], unsupported);
        var (stdout, error) = await RunGhAsync(workingDirectory,
            ["issue", "list", "--state", "open", "--json", "number,title,state,url", "--limit", "20"], ct);
        return (error is null ? ParseIssuesJson(stdout) : [], error);
    }

    private async Task<string?> UnsupportedFetchHostAsync(string workingDirectory, CancellationToken ct)
    {
        // Keep gh's own resolution when the user explicitly overrides a local repo,
        // or when the configured Git host might be GitHub Enterprise or an SSH alias.
        if (!_machine.IsRemote && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GH_REPO")))
            return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var result = await _machine.RunAsync(workingDirectory, "git", ["remote", "-v"], timeout.Token);
            if (result.ExitCode != 0) return null;
            var unsupported = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var line in result.StdOut.Split('\n'))
            {
                var match = FetchRemoteLine.Match(line.Trim());
                if (!match.Success) continue;
                if (KnownNonGitHubProvider(match.Groups[1].Value) is not { } provider) return null;
                unsupported.Add(provider);
            }
            return unsupported.Count == 0 ? null
                : $"当前仓库的托管平台暂不支持读取拉取请求或 Issue（{string.Join("、", unsupported)}）。";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static string? KnownNonGitHubProvider(string remote)
    {
        if (remote.Any(char.IsWhiteSpace) || remote.Contains('\\')) return null;
        var colon = remote.IndexOf(':');
        // Git SCP syntax: git@host:owner/repo. A colon following an initial
        // path component (or a Windows drive letter) is not a network remote.
        if (colon > 1 && !remote.Contains("://", StringComparison.Ordinal) &&
            !remote.AsSpan(0, colon).Contains('/'))
            remote = $"ssh://{remote[..colon]}/{remote[(colon + 1)..]}";
        if (!Uri.TryCreate(remote, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "ssh" or "git"))
            return null;

        return uri.Host.ToLowerInvariant().TrimEnd('.') switch
        {
            "gitlab.com" or "altssh.gitlab.com" => "GitLab",
            "bitbucket.org" or "altssh.bitbucket.org" => "Bitbucket",
            "dev.azure.com" or "ssh.dev.azure.com" or "vs-ssh.visualstudio.com" => "Azure DevOps",
            "codeberg.org" => "Codeberg",
            "gitee.com" => "Gitee",
            var host when host.EndsWith(".visualstudio.com", StringComparison.Ordinal) => "Azure DevOps",
            _ => null
        };
    }

    public static IReadOnlyList<PullRequestSummary> ParsePullRequestsJson(string json)
    {
        var list = new List<PullRequestSummary>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                list.Add(new PullRequestSummary(
                    item.TryGetProperty("number", out var n) ? n.GetInt32() : 0,
                    item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                    item.TryGetProperty("state", out var s) ? s.GetString() ?? "" : "",
                    item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "",
                    item.TryGetProperty("headRefName", out var b) ? b.GetString() ?? "" : ""));
            }
        }
        catch (JsonException) { }
        return list;
    }

    public static IReadOnlyList<IssueSummary> ParseIssuesJson(string json)
    {
        var list = new List<IssueSummary>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                list.Add(new IssueSummary(
                    item.TryGetProperty("number", out var n) ? n.GetInt32() : 0,
                    item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "",
                    item.TryGetProperty("state", out var s) ? s.GetString() ?? "" : "",
                    item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : ""));
            }
        }
        catch (JsonException) { }
        return list;
    }

    public async Task<bool> HasMergedHeadAsync(string directory, string branch, string head, CancellationToken token)
    {
        if (head.Length is not (40 or 64) || !head.All(char.IsAsciiHexDigit)) return false;
        var remotes = await _machine.RunAsync(directory, "git", ["remote"], token);
        if (remotes.ExitCode != 0) return false;
        var names = remotes.StdOut.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var primary = names.Contains("origin", StringComparer.Ordinal) ? "origin" : names.FirstOrDefault();
        if (primary is null || await RemoteRepositoryAsync(directory, primary, false, token) is not { } project) return false;

        var settings = await _machine.RunAsync(directory, "git",
            ["config", "--get-regexp", @"^(branch\..*\.(remote|pushremote)|remote\.pushdefault)$"], token);
        if (settings.ExitCode is not (0 or 1)) return false;
        string? Config(string key) => settings.StdOut.Split('\n', StringSplitOptions.TrimEntries)
            .LastOrDefault(line => line.StartsWith(key + " ", StringComparison.Ordinal))?[(key.Length + 1)..].TrimStart();
        var pushRemote = Config($"branch.{branch}.pushremote") ?? Config("remote.pushdefault") ??
            Config($"branch.{branch}.remote") ?? primary;
        if (!names.Contains(pushRemote, StringComparer.Ordinal) ||
            await RemoteRepositoryAsync(directory, pushRemote, true, token) is not { } source ||
            !string.Equals(project.Host, source.Host, StringComparison.OrdinalIgnoreCase)) return false;

        var sourceInfo = await ReadRepositoryAsync(directory, source.Host, source.Name, token);
        if (sourceInfo is null) return false;
        var targets = new[] { project.Name, sourceInfo.Name, sourceInfo.Parent };
        foreach (var target in targets.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var repository = string.Equals(target, sourceInfo.Name, StringComparison.OrdinalIgnoreCase)
                ? sourceInfo : await ReadRepositoryAsync(directory, source.Host, target, token);
            if (repository is null || repository.DefaultBranch == branch) continue;
            var (prs, error) = await RunGhAsync(directory, ["pr", "list", "--repo", $"{source.Host}/{repository.Name}",
                "--state", "merged", "--head", branch, "--base", repository.DefaultBranch, "--limit", "100", "--json",
                "state,headRefName,headRefOid,baseRefName,headRepository,headRepositoryOwner"], token);
            try
            {
                if (error is null && MatchMergedHead(prs, sourceInfo.Name, repository.DefaultBranch, branch, head)) return true;
            }
            catch (JsonException) { }
        }
        return false;
    }

    private async Task<(string Host, string Name)?> RemoteRepositoryAsync(string directory, string remote, bool push,
        CancellationToken token)
    {
        var args = push ? new[] { "remote", "get-url", "--push", "--", remote } : ["remote", "get-url", "--", remote];
        var result = await _machine.RunAsync(directory, "git", args, token);
        if (result.ExitCode != 0) return null;
        var url = result.StdOut.Trim();
        // Normalize Git's SCP syntax before passing the repository to gh.
        var colon = url.IndexOf(':');
        if (colon > 0 && !url.Contains("://", StringComparison.Ordinal))
            url = $"ssh://{url[..colon]}/{url[(colon + 1)..]}";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "ssh" or "git"))
            return null;
        var name = uri.AbsolutePath.Trim('/');
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return uri.Host.Length > 0 && IsRepositoryName(name) ? (uri.Host, name) : null;
    }

    private sealed record RepositoryInfo(string Name, string DefaultBranch, string? Parent);

    private async Task<RepositoryInfo?> ReadRepositoryAsync(string directory, string host, string name, CancellationToken token)
    {
        var (json, error) = await RunGhAsync(directory, ["repo", "view", $"{host}/{name}",
            "--json", "nameWithOwner,defaultBranchRef,parent"], token);
        if (error is not null) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var repo = doc.RootElement;
            if (Value(repo, "nameWithOwner") is not { } full || !IsRepositoryName(full) ||
                Value(Property(repo, "defaultBranchRef"), "name") is not { Length: > 0 } branch) return null;
            var parent = Property(repo, "parent");
            var parentName = $"{Value(Property(parent, "owner"), "login")}/{Value(parent, "name")}";
            return new(full, branch, IsRepositoryName(parentName) ? parentName : null);
        }
        catch (JsonException) { return null; }
    }

    private static bool IsRepositoryName(string name)
    {
        var parts = name.Split('/');
        return parts.Length == 2 && parts.All(part => part.Length > 0 && part is not ("." or "..") &&
            part.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.'));
    }

    internal static bool MatchMergedHead(string json, string repo, string baseBranch, string branch, string head)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;
        return doc.RootElement.EnumerateArray().Any(pr =>
        {
            var source = Property(pr, "headRepository");
            var owner = Value(Property(pr, "headRepositoryOwner"), "login");
            var name = Value(source, "name");
            var full = Value(source, "nameWithOwner") ?? (owner is null || name is null ? null : $"{owner}/{name}");
            return Value(pr, "state") == "MERGED" && Value(pr, "baseRefName") == baseBranch &&
                Value(pr, "headRefName") == branch && string.Equals(Value(pr, "headRefOid"), head, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(full, repo, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static JsonElement Property(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value : default;

    private static string? Value(JsonElement element, string key) =>
        Property(element, key) is { ValueKind: JsonValueKind.String } item ? item.GetString() : null;

    private async Task<(string StdOut, string? Error)> RunGhAsync(string cwd, IReadOnlyList<string> args, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var result = await _machine.RunAsync(cwd, "gh", args, timeout.Token,
                environment: new Dictionary<string, string> { ["GH_PROMPT_DISABLED"] = "1" });
            return result.ExitCode == 0 ? (result.StdOut, null)
                : ("", result.StdErr.Trim() is { Length: > 0 } error ? error : "无法读取 GitHub 仓库数据。");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ("", "GitHub CLI 请求超时。");
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode is 2 or 3)
        {
            return ("", "无法启动 GitHub CLI (gh)。请确认已安装 gh，且项目目录存在。");
        }
    }
}
