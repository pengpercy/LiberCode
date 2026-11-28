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
    {
        var (code, stdout) = await RunGhAsync(workingDirectory, ["pr", "list", "--state", "open", "--json", "number,title,state,url,headRefName", "--limit", "20"], ct);
        if (code != 0 || string.IsNullOrWhiteSpace(stdout))
            return [];

        return ParsePullRequestsJson(stdout);
    }

    public async Task<IReadOnlyList<IssueSummary>> ListOpenIssuesAsync(string workingDirectory, CancellationToken ct = default)
    {
        var (code, stdout) = await RunGhAsync(workingDirectory, ["issue", "list", "--state", "open", "--json", "number,title,state,url", "--limit", "20"], ct);
        if (code != 0 || string.IsNullOrWhiteSpace(stdout))
            return [];

        return ParseIssuesJson(stdout);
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

    private static async Task<(int ExitCode, string StdOut)> RunGhAsync(string cwd, IReadOnlyList<string> args, CancellationToken ct)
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

        try
        {
            using var p = Process.Start(psi);
            if (p is null) return (-1, string.Empty);
            var stdout = await p.StandardOutput.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            return (p.ExitCode, stdout);
        }
        catch
        {
            return (-1, string.Empty);
        }
    }
}
