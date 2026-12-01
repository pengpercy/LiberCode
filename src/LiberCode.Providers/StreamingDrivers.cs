using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using ActivityKind = LiberCode.Contracts.ActivityKind;

namespace LiberCode.Providers;

public enum ProviderStreamEventKind
{
    TextDelta,
    ReasoningDelta,
    ToolCallStarted,
    ToolCallCompleted,
    SessionIdentity,
    Subagent,
    Completed,
    Error
}

public sealed record ProviderStreamEvent(
    ProviderStreamEventKind Kind,
    string Text,
    string? ToolName = null,
    string? Detail = null,
    ProviderSubagentUpdate? Subagent = null,
    string? ActivityId = null,
    ActivityKind? Activity = null,
    bool StartsMessage = false,
    IReadOnlyList<string>? ChangedFiles = null);

public sealed record ProviderTurnRequest(
    string WorkingDirectory,
    string Prompt,
    ModelSelection Selection,
    RuntimeMode RuntimeMode,
    InteractionMode InteractionMode,
    ProviderLaunch? Launch = null,
    ProviderConfiguration? Configuration = null,
    string? SessionDirectory = null,
    IReadOnlyList<MessageAttachment>? Attachments = null,
    string? Command = null,
    string? CommandArguments = null,
    string? TrailingCommandText = null,
    string? ResumeSessionId = null,
    ProviderOrchestrator? Orchestrator = null,
    bool IsDelegated = false);

public interface IStreamingProviderDriver : IProviderDriver
{
    IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(
        ProviderTurnRequest request,
        CancellationToken cancellationToken = default);
}

internal static class ProviderProcess
{
    internal static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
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
        var attachments = request.Attachments ?? [];
        var usesContentBlocks = request.TrailingCommandText is not null || attachments.Any(item => item.IsImage);
        var psi = new ProcessStartInfo(request.Launch?.Executable ?? "claude")
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = usesContentBlocks,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        request.Launch?.Apply(psi);
        psi.ArgumentList.Add("-p");
        if (request.Orchestrator is { } interfaceLaunch)
        {
            psi.ArgumentList.Add("--mcp-config");
            psi.ArgumentList.Add("{\"mcpServers\":{\"libercode\":" + interfaceLaunch.AsStdioJson() + "}}");
        }
        if (ProviderOrchestrationEvents.IsSessionId(request.ResumeSessionId))
        {
            psi.ArgumentList.Add("--resume");
            psi.ArgumentList.Add(request.ResumeSessionId!);
        }
        if (request.InteractionMode == InteractionMode.Plan || request.IsDelegated && request.RuntimeMode != RuntimeMode.FullAccess)
        {
            psi.ArgumentList.Add("--permission-mode");
            psi.ArgumentList.Add(request.InteractionMode == InteractionMode.Plan ? "plan" :
                request.RuntimeMode == RuntimeMode.AutoAcceptEdits ? "acceptEdits" : "default");
        }
        if (usesContentBlocks)
        {
            psi.ArgumentList.Add("--input-format");
            psi.ArgumentList.Add("stream-json");
            psi.StandardInputEncoding = new UTF8Encoding(false);
        }
        psi.ArgumentList.Add("--output-format");
        psi.ArgumentList.Add("stream-json");
        psi.ArgumentList.Add("--verbose");
        psi.ArgumentList.Add("--include-partial-messages");
        var effort = request.Selection.Effort.ToLowerInvariant();
        if (effort is "low" or "medium" or "high" or "xhigh" or "max")
        {
            psi.ArgumentList.Add("--effort");
            psi.ArgumentList.Add(effort);
        }
        if (!string.IsNullOrWhiteSpace(request.Selection.ModelId))
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(request.Selection.ModelId);
        }
        if (!usesContentBlocks)
        {
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(ProviderAttachmentInput.WithFilePaths(request.Prompt, attachments));
        }

        using var proc = Process.Start(ProviderSetup.WrapRemote(psi, request.Launch));
        if (proc is null)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, "Unable to launch `claude` CLI.");
            yield break;
        }

        using var stop = cancellationToken.Register(() => ProviderProcess.Stop(proc));
        var stderr = proc.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            if (usesContentBlocks)
            {
                var message = await ProviderAttachmentInput.ClaudeMessageAsync(request, cancellationToken);
                await proc.StandardInput.WriteLineAsync(message.AsMemory(), cancellationToken);
                proc.StandardInput.Close();
            }
            var streamedText = false;
            while (await proc.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                foreach (var orchestration in ProviderOrchestrationEvents.ParseClaude(line)) yield return orchestration;
                if (ProviderOrchestrationEvents.IsClaudeChildFrame(line)) continue;
                var evt = ParseClaudeNdjsonLine(line, streamedText, out var partialText);
                streamedText |= partialText;
                if (evt is not null)
                    yield return evt;
            }

            await proc.WaitForExitAsync(cancellationToken);
            var error = await stderr;
            yield return proc.ExitCode == 0
                ? new ProviderStreamEvent(ProviderStreamEventKind.Completed, string.Empty)
                : new ProviderStreamEvent(ProviderStreamEventKind.Error, $"CLI 退出码 {proc.ExitCode}。{error.Trim()}");
        }
        finally
        {
            ProviderProcess.Stop(proc);
        }
    }

    public static ProviderStreamEvent? ParseClaudeNdjsonLine(string jsonLine) =>
        ParseClaudeNdjsonLine(jsonLine, false, out _);

    private static ProviderStreamEvent? ParseClaudeNdjsonLine(string jsonLine, bool streamedText, out bool partialText)
    {
        partialText = false;
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeProp))
                return null;

            var type = typeProp.GetString();
            if (type == "stream_event" && root.TryGetProperty("event", out var update) &&
                update.TryGetProperty("delta", out var delta))
            {
                if (delta.TryGetProperty("text", out var text))
                {
                    partialText = true;
                    return new ProviderStreamEvent(ProviderStreamEventKind.TextDelta, text.GetString() ?? "");
                }
                if (delta.TryGetProperty("thinking", out var thought))
                    return new ProviderStreamEvent(ProviderStreamEventKind.ReasoningDelta, thought.GetString() ?? "");
            }
            if (type == "result" && root.TryGetProperty("is_error", out var failed) && failed.ValueKind == JsonValueKind.True)
                return new ProviderStreamEvent(ProviderStreamEventKind.Error, root.GetRawText());
            if (type == "assistant" &&
                root.TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in content.EnumerateArray())
                {
                    if (!streamedText && block.TryGetProperty("type", out var bt) && bt.GetString() == "text" &&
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
        var psi = new ProcessStartInfo(request.Launch?.Executable ?? "codex")
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        request.Launch?.Apply(psi);
        if (request.Orchestrator is { } interfaceLaunch)
        {
            AddConfig("mcp_servers.libercode.command=" + ProviderOrchestrator.Encode(interfaceLaunch.Command));
            AddConfig("mcp_servers.libercode.args=[" + string.Join(',', interfaceLaunch.Arguments.Select(ProviderOrchestrator.Encode)) + "]");
        }
        if (request.InteractionMode == InteractionMode.Plan || request.IsDelegated && request.RuntimeMode != RuntimeMode.FullAccess)
            AddConfig(request.InteractionMode == InteractionMode.Plan ? "sandbox_mode=\"read-only\"" : "sandbox_mode=\"workspace-write\"");
        void AddConfig(string value)
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(value);
        }
        var effort = request.Selection.Effort.ToLowerInvariant();
        if (effort is "minimal" or "low" or "medium" or "high" or "xhigh")
            AddConfig("model_reasoning_effort=" + ProviderOrchestrator.Encode(effort));
        psi.ArgumentList.Add("exec");
        var resume = ProviderOrchestrationEvents.IsSessionId(request.ResumeSessionId);
        if (resume) psi.ArgumentList.Add("resume");
        psi.ArgumentList.Add("--json");
        if (!string.IsNullOrWhiteSpace(request.Selection.ModelId))
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(request.Selection.ModelId);
        }
        var attachments = request.Attachments ?? [];
        foreach (var image in attachments.Where(item => item.IsImage))
        {
            psi.ArgumentList.Add("--image");
            psi.ArgumentList.Add(image.FilePath);
        }
        psi.ArgumentList.Add("--");
        if (resume) psi.ArgumentList.Add(request.ResumeSessionId!);
        var prompt = ProviderAttachmentInput.WithFilePaths(request.Prompt, attachments.Where(item => !item.IsImage));
        psi.ArgumentList.Add(prompt.Length == 0 ? "Describe the attached image(s)." : prompt);

        using var proc = Process.Start(ProviderSetup.WrapRemote(psi, request.Launch));
        if (proc is null)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, "Unable to launch `codex` CLI.");
            yield break;
        }

        using var stop = cancellationToken.Register(() => ProviderProcess.Stop(proc));
        var stderr = proc.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            while (await proc.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                foreach (var orchestration in ProviderOrchestrationEvents.ParseCodex(line)) yield return orchestration;
                var evt = ParseCodexJsonlLine(line);
                if (evt is not null)
                    yield return evt;
            }

            await proc.WaitForExitAsync(cancellationToken);
            var error = await stderr;
            yield return proc.ExitCode == 0
                ? new ProviderStreamEvent(ProviderStreamEventKind.Completed, string.Empty)
                : new ProviderStreamEvent(ProviderStreamEventKind.Error, $"CLI 退出码 {proc.ExitCode}。{error.Trim()}");
        }
        finally
        {
            ProviderProcess.Stop(proc);
        }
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
            if (type is "error" or "turn.failed")
                return new ProviderStreamEvent(ProviderStreamEventKind.Error, root.GetRawText());
            if ((type is "item.started" or "item.completed") && root.TryGetProperty("item", out var item))
            {
                if (type == "item.completed" && item.TryGetProperty("type", out var it) && it.GetString() == "agent_message" &&
                    item.TryGetProperty("text", out var txt))
                {
                    return new ProviderStreamEvent(ProviderStreamEventKind.TextDelta, txt.GetString() ?? string.Empty, StartsMessage: true);
                }
                if (type == "item.completed" && item.TryGetProperty("type", out var reason) &&
                    reason.GetString() == "reasoning" && item.TryGetProperty("text", out var thought))
                    return new ProviderStreamEvent(ProviderStreamEventKind.ReasoningDelta, thought.GetString() ?? "", ActivityId: Text(item, "id"));
                if (item.TryGetProperty("type", out var it2) && it2.GetString() == "command_execution" &&
                    item.TryGetProperty("command", out var cmd))
                {
                    return new ProviderStreamEvent(
                        type == "item.started" ? ProviderStreamEventKind.ToolCallStarted : ProviderStreamEventKind.ToolCallCompleted,
                        cmd.GetString() ?? "", "shell",
                        Text(item, "aggregated_output"), ActivityId: Text(item, "id"), Activity: ActivityKind.Command);
                }
                if (Text(item, "type") == "file_change" && item.TryGetProperty("changes", out var changes) && changes.ValueKind == JsonValueKind.Array)
                {
                    var files = changes.EnumerateArray().Select(change => Text(change, "path"))
                        .OfType<string>().Where(path => path.Length > 0).ToArray();
                    return new ProviderStreamEvent(type == "item.started" ? ProviderStreamEventKind.ToolCallStarted : ProviderStreamEventKind.ToolCallCompleted,
                        string.Join("\n", files), "file_change", ActivityId: Text(item, "id"), Activity: ActivityKind.FileEdit, ChangedFiles: files);
                }
            }
        }
        catch (JsonException) { }
        return null;
    }

    private static string? Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}
