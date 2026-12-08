using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private const string PiSelectionFailed = "Pi 未能确认所选模型或推理等级。请刷新提供方状态后重试，消息未发送。";
    private const string PiSelectionTimedOut = "等待 Pi 确认所选模型或推理等级超时，消息未发送。";
    private const string PiCompactUnavailable = "当前 Pi 会话不支持压缩上下文，消息未发送。";

    private static bool IsPiCompact(string? command, string prompt)
    {
        if (command == "compact") return true;
        var text = prompt.AsSpan().TrimStart();
        const string compact = "/compact";
        return text.StartsWith(compact, StringComparison.Ordinal) &&
            (text.Length == compact.Length || char.IsWhiteSpace(text[compact.Length]));
    }

    private static string[]? PiTurnArguments(string[] configured, ModelSelection selection)
    {
        var explicitModel = selection.ModelId is not ("" or "default");
        var explicitEffort = !string.IsNullOrEmpty(selection.Effort);
        var separator = selection.ModelId.IndexOf('/');
        if (explicitModel && (!IsPiDisplayIdentity(selection.ModelId) || selection.ModelId.StartsWith('-') ||
            separator < 1 || separator == selection.ModelId.Length - 1) ||
            explicitEffort && !PiThinkingLevels.Contains(selection.Effort))
            return null;

        var args = new List<string> { "--mode", "rpc", "--no-session" };
        if (!configured.Any(IsPiTrustOption)) args.Add("--no-approve");
        for (var index = 0; index < configured.Length; ++index)
        {
            var argument = configured[index];
            // NormalizePiArguments stores managed pairs as adjacent elements.
            if (PiArgumentHasValue(argument))
            {
                var value = configured[++index];
                if (explicitModel && argument is ("--model" or "--provider") ||
                    explicitEffort && argument == "--thinking") continue;
                args.AddRange([argument, value]);
            }
            else args.Add(argument);
        }
        // Pi's CLI resolver can match the complete provider/model reference
        // against exact inventory entries before considering split or fuzzy matching.
        // Avoid set_model and set_thinking_level: some installed releases
        // persist those RPCs to the user's global defaults even in RPC mode.
        if (explicitModel) args.AddRange(["--model", selection.ModelId]);
        if (explicitEffort) args.AddRange(["--thinking", selection.Effort]);
        return args.ToArray();
    }

    private static async Task<string?> ConfirmPiTurnSelectionAsync(RpcProcess rpc, ModelSelection selection, CancellationToken ct)
    {
        if (selection.ModelId is "" or "default" && string.IsNullOrEmpty(selection.Effort)) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var token = deadline.Token;
        try
        {
            (string Provider, string Id)? exact = null;
            if (selection.ModelId is not ("" or "default"))
            {
                var inventory = await RequestPiSelectionAsync(rpc, "get_available_models", token);
                if (Field(inventory, "models") is not { ValueKind: JsonValueKind.Array } models ||
                    (exact = ResolvePiSelection(selection.ModelId, models)) is null)
                    return PiSelectionFailed;
            }
            var state = await RequestPiSelectionAsync(rpc, "get_state", token);
            var selected = Field(state, "model");
            if (exact is { } pair && (Text(selected, "provider") != pair.Provider || Text(selected, "id") != pair.Id) ||
                !string.IsNullOrEmpty(selection.Effort) && Text(state, "thinkingLevel") != selection.Effort)
                return PiSelectionFailed;
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return PiSelectionTimedOut; }
        catch (Exception error) when (IsPiProbeFailure(error)) { return PiSelectionFailed; }
    }

    private static (string Provider, string Id)? ResolvePiSelection(string slug, JsonElement models)
    {
        // As in T3, use the model inventory before attempting a string split:
        // both the Pi provider and model ID can contain a slash.
        (string Provider, string Id)? found = null;
        foreach (var model in models.EnumerateArray())
        {
            var provider = Text(model, "provider");
            var id = Text(model, "id");
            if (!IsPiDisplayIdentity(provider) || !IsPiDisplayIdentity(id) || provider + "/" + id != slug) continue;
            if (found is { } prior && prior != (provider, id)) return null;
            found = (provider, id);
        }
        if (found is not null) return found;
        // For a configured custom slug not listed by the CLI yet, the native
        // get_state response must prove that exact provider-and-model pair.
        var separator = slug.IndexOf('/');
        if (separator < 1 || separator >= slug.Length - 1) return null;
        var left = slug[..separator];
        var right = slug[(separator + 1)..];
        return IsPiDisplayIdentity(left) && IsPiDisplayIdentity(right) ? (left, right) : null;
    }

    private static async Task<JsonElement> RequestPiSelectionAsync(RpcProcess rpc, string operation, CancellationToken ct)
    {
        var result = await rpc.RequestAsync("\"type\":" + Quote(operation), true, ct, notification =>
        {
            // Initial setup is not a turn and cannot approve a blocking extension prompt.
            if (Text(notification, "type") == "extension_ui_request" &&
                Text(notification, "method") is "confirm" or "select" or "input" or "editor")
                throw new InvalidDataException("Pi needs interactive input while applying its selection.");
        });
        if (Text(result, "type") != "response" || Text(result, "command") != operation ||
            Field(result, "success").ValueKind != JsonValueKind.True ||
            Field(result, "data").ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Pi did not acknowledge its requested selection.");
        return Field(result, "data");
    }
}
