using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public enum ProviderStreamEventKind
{
    TextDelta,
    ReasoningDelta,
    ToolCallStarted,
    ToolCallCompleted,
    Completed,
    Error
}

public sealed record ProviderStreamEvent(
    ProviderStreamEventKind Kind,
    string Text,
    string? ToolName = null,
    string? Detail = null);

public sealed record ProviderTurnRequest(
    string WorkingDirectory,
    string Prompt,
    ModelSelection Selection,
    RuntimeMode RuntimeMode,
    InteractionMode InteractionMode);

public interface IStreamingProviderDriver : IProviderDriver
{
    IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(
        ProviderTurnRequest request,
        CancellationToken cancellationToken = default);
}

public sealed class ProviderProbeService
{
    public async Task<IReadOnlyList<ProviderInstanceInfo>> ProbeAllAsync(CancellationToken ct = default)
    {
        var defaults = BuiltInProviderCatalog.GetDefaultInstances();
        var tasks = defaults.Select(async info =>
        {
            var binary = info.Driver switch
            {
                ProviderDriverKind.Claude => "claude",
                ProviderDriverKind.Codex => "codex",
                ProviderDriverKind.Antigravity => "agy",
                ProviderDriverKind.OpenCode => "opencode",
                ProviderDriverKind.Cursor => "cursor-agent",
                ProviderDriverKind.Grok => "grok",
                ProviderDriverKind.Kiro => "kiro-cli",
                ProviderDriverKind.Pi => "pi",
                _ => null
            };

            if (binary is null)
                return info;

            var found = await CheckBinaryExistsAsync(binary, ct);
            return info with { IsAvailable = found };
        });

        return await Task.WhenAll(tasks);
    }

    private static async Task<bool> CheckBinaryExistsAsync(string binary, CancellationToken ct)
    {
        var locator = OperatingSystem.IsWindows() ? "where" : "which";
        var psi = new ProcessStartInfo(locator)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add(binary);

        try
        {
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
            await proc.WaitForExitAsync(timeoutCts.Token);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}

public sealed class ClaudeCliDriver : IStreamingProviderDriver
{
    public ProviderDriverKind Kind => ProviderDriverKind.Claude;
    public string DisplayName => "Claude";

    public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(BuiltInProviderCatalog.GetDefaultInstances().First(p => p.Driver == Kind));

    public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(
        ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo("claude")
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add(request.Prompt);
        psi.ArgumentList.Add("--output-format");
        psi.ArgumentList.Add("stream-json");
        psi.ArgumentList.Add("--verbose");
        if (!string.IsNullOrWhiteSpace(request.Selection.ModelId))
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(request.Selection.ModelId);
        }

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, "Unable to launch `claude` CLI.");
            yield break;
        }

        while (await proc.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var evt = ParseClaudeNdjsonLine(line);
            if (evt is not null)
                yield return evt;
        }

        await proc.WaitForExitAsync(cancellationToken);
        yield return new ProviderStreamEvent(ProviderStreamEventKind.Completed, string.Empty);
    }

    public static ProviderStreamEvent? ParseClaudeNdjsonLine(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp))
                return null;

            var type = typeProp.GetString();
            if (type == "assistant" &&
                root.TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in content.EnumerateArray())
                {
                    if (block.TryGetProperty("type", out var bt) && bt.GetString() == "text" &&
                        block.TryGetProperty("text", out var textProp))
                    {
                        return new ProviderStreamEvent(ProviderStreamEventKind.TextDelta, textProp.GetString() ?? string.Empty);
                    }
                    if (block.TryGetProperty("type", out var bt2) && bt2.GetString() == "tool_use" &&
                        block.TryGetProperty("name", out var nameProp))
                    {
                        return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallStarted, nameProp.GetString() ?? "tool", nameProp.GetString());
                    }
                }
            }
            if (type == "result" && root.TryGetProperty("result", out var resProp))
            {
                return new ProviderStreamEvent(ProviderStreamEventKind.Completed, resProp.GetString() ?? string.Empty);
            }
        }
        catch (JsonException) { }
        return null;
    }
}

public sealed class CodexCliDriver : IStreamingProviderDriver
{
    public ProviderDriverKind Kind => ProviderDriverKind.Codex;
    public string DisplayName => "Codex";

    public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(BuiltInProviderCatalog.GetDefaultInstances().First(p => p.Driver == Kind));

    public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(
        ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo("codex")
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("exec");
        psi.ArgumentList.Add("--json");
        if (!string.IsNullOrWhiteSpace(request.Selection.ModelId))
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(request.Selection.ModelId);
        }
        psi.ArgumentList.Add(request.Prompt);

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, "Unable to launch `codex` CLI.");
            yield break;
        }

        while (await proc.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var evt = ParseCodexJsonlLine(line);
            if (evt is not null)
                yield return evt;
        }

        await proc.WaitForExitAsync(cancellationToken);
        yield return new ProviderStreamEvent(ProviderStreamEventKind.Completed, string.Empty);
    }

    public static ProviderStreamEvent? ParseCodexJsonlLine(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp))
                return null;

            var type = typeProp.GetString();
            if (type == "item.completed" && root.TryGetProperty("item", out var item))
            {
                if (item.TryGetProperty("type", out var it) && it.GetString() == "agent_message" &&
                    item.TryGetProperty("text", out var txt))
                {
                    return new ProviderStreamEvent(ProviderStreamEventKind.TextDelta, txt.GetString() ?? string.Empty);
                }
                if (item.TryGetProperty("type", out var it2) && it2.GetString() == "command_execution" &&
                    item.TryGetProperty("command", out var cmd))
                {
                    return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallCompleted, cmd.GetString() ?? string.Empty, "shell");
                }
            }
        }
        catch (JsonException) { }
        return null;
    }
}
