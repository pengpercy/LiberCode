using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private static async Task<string> ExpandPiLocalSkillsAsync(RpcProcess rpc, string prompt, CancellationToken ct)
    {
        const int maxSkill = 128 * 1024;
        const int maxCombined = 512 * 1024;
        if (!prompt.Contains('$')) return prompt;
        var names = Regex.Matches(prompt, @"(?<!\S)\$(\S+)").Select(m => m.Groups[1].Value)
            .Where(n => n.Length <= 160).Distinct(StringComparer.Ordinal).ToArray();
        if (names.Length == 0) return prompt;
        var native = Regex.Match(prompt, @"\A/skill:([^\s]+)").Groups[1].Value;
        if (!names.Any(n => n != native)) return prompt;
        JsonElement inventory;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        try { inventory = await RequestPiProbeAsync(rpc, "get_commands", deadline.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return prompt; }
        catch (Exception error) when (error is EndOfStreamException or InvalidDataException or JsonException) { return prompt; }
        if (Field(inventory, "commands") is not { ValueKind: JsonValueKind.Array } commands) return prompt;
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var command in commands.EnumerateArray())
        {
            var name = Text(command, "name");
            if (Text(command, "source") != "skill" || !name.StartsWith("skill:", StringComparison.Ordinal)) continue;
            var path = Text(Field(command, "sourceInfo"), "path");
            if (Path.IsPathFullyQualified(path)) paths.TryAdd(name[6..], path);
        }

        var result = new StringBuilder();
        foreach (var name in names)
        {
            ct.ThrowIfCancellationRequested();
            if (name == native || !paths.TryGetValue(name, out var path)) continue;
            // Only the actual local Pi route's registration supplies this path.
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length is 0 or > maxSkill || file.LinkTarget is not null ||
                    !file.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase)) continue;
                using var reader = new StreamReader(file.OpenRead(), new UTF8Encoding(false, true));
                var buffer = new char[maxSkill + 1];
                var count = await reader.ReadBlockAsync(buffer.AsMemory(), ct);
                if (count > maxSkill) continue;
                var body = Regex.Replace(new string(buffer, 0, count), @"\A---[ \t]*\r?\n[\s\S]*?\r?\n---[ \t]*(?:\r?\n|\z)", "").Trim();
                if (body.Length == 0) continue;
                var block = $"\n\n<skill name=\"{System.Security.SecurityElement.Escape(name)}\" location=\"{System.Security.SecurityElement.Escape(path)}\">\nReferences are relative to {file.DirectoryName}.\n\n{body}\n</skill>";
                if (result.Length + block.Length > maxCombined) break;
                result.Append(block);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return result.Length == 0 ? prompt : prompt + result;
    }
}
