using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace LiberCode.Core.Integrations;

public sealed record PullRequestSummary(int Number, string Title, string State, string Url, string HeadRefName);
public sealed record IssueSummary(int Number, string Title, string State, string Url);

/// <summary>
/// Zero-reflection GitHub CLI (gh) integration for Pull Requests & Issues.
/// </summary>
public sealed class GitHubSourceControlService
{
    public async Task<IReadOnlyList<PullRequestSummary>> ListOpenPullRequestsAsync(string workingDirectory, CancellationToken ct = default)
        => (await GetOpenPullRequestsAsync(workingDirectory, ct)).Items;

    public async Task<IReadOnlyList<IssueSummary>> ListOpenIssuesAsync(string workingDirectory, CancellationToken ct = default)
        => (await GetOpenIssuesAsync(workingDirectory, ct)).Items;

    public async Task<(IReadOnlyList<PullRequestSummary> Items, string? Error)> GetOpenPullRequestsAsync(
        string workingDirectory, CancellationToken ct = default)
    {
        var (stdout, error) = await RunGhAsync(workingDirectory,
            ["pr", "list", "--state", "open", "--json", "number,title,state,url,headRefName", "--limit", "20"], ct);
        return (error is null ? ParsePullRequestsJson(stdout) : [], error);
    }

    public async Task<(IReadOnlyList<IssueSummary> Items, string? Error)> GetOpenIssuesAsync(
        string workingDirectory, CancellationToken ct = default)
    {
        var (stdout, error) = await RunGhAsync(workingDirectory,
            ["issue", "list", "--state", "open", "--json", "number,title,state,url", "--limit", "20"], ct);
        return (error is null ? ParseIssuesJson(stdout) : [], error);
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

    private static async Task<(string StdOut, string? Error)> RunGhAsync(string cwd, IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("gh")
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        psi.Environment["GH_PROMPT_DISABLED"] = "1";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var process = Process.Start(psi);
            if (process is null) return ("", "无法启动 GitHub CLI (gh)。");
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(timeout.Token));
                var error = (await stderr).Trim();
                return process.ExitCode == 0 ? (await stdout, null)
                    : ("", error.Length == 0 ? "无法读取 GitHub 仓库数据。" : error);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                ct.ThrowIfCancellationRequested();
                return ("", "GitHub CLI 请求超时。");
            }
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode is 2 or 3)
        {
            return ("", "无法启动 GitHub CLI (gh)。请确认已安装 gh，且项目目录存在。");
        }
    }
}
