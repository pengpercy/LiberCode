using System.Text;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

internal static class ProviderAttachmentInput
{
    internal static string WithFilePaths(string prompt, IEnumerable<MessageAttachment> files)
    {
        var paths = files.Select(file => JsonSerializer.Serialize(file.FilePath, LiberCodeJsonContext.Default.String)).ToArray();
        return paths.Length == 0 ? prompt : $"{prompt}\n\nAttached files (local paths):\n{string.Join('\n', paths.Select(path => $"- {path}"))}";
    }

    internal static async Task<string> ClaudeMessageAsync(ProviderTurnRequest request, CancellationToken ct, string? promptUuid = null)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("type", "user");
            if (promptUuid is not null)
            {
                json.WriteString("uuid", promptUuid);
                json.WriteNull("parent_tool_use_id");
            }
            json.WriteStartObject("message");
            json.WriteString("role", "user");
            json.WriteStartArray("content");
            var attachments = request.Attachments ?? [];
            var prompt = request.Prompt;
            if (request.Selection.Effort.Equals("ultrathink", StringComparison.OrdinalIgnoreCase))
            {
                var trimmed = prompt.Trim();
                if (trimmed.Length > 0 && !trimmed.StartsWith("Ultrathink:", StringComparison.Ordinal) &&
                    !System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"^/[^\s/]+(?:\s|$)"))
                    prompt = "Ultrathink:\n" + trimmed;
            }
            WriteText(json, WithFilePaths(prompt, attachments.Where(item => !item.IsImage)));
            foreach (var image in attachments.Where(item => item.IsImage))
            {
                json.WriteStartObject();
                json.WriteString("type", "image");
                json.WriteStartObject("source");
                json.WriteString("type", "base64");
                json.WriteString("media_type", image.MimeType);
                json.WriteBase64String("data", await File.ReadAllBytesAsync(image.FilePath, ct));
                json.WriteEndObject();
                json.WriteEndObject();
            }
            if (request.TrailingCommandText is { } command)
                WriteText(json, command);
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    internal static async Task<string> AcpMessageAsync(ProviderTurnRequest request, string sessionId, int id, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("jsonrpc", "2.0");
            json.WriteNumber("id", id);
            json.WriteString("method", "session/prompt");
            json.WriteStartObject("params");
            json.WriteString("sessionId", sessionId);
            json.WriteStartArray("prompt");
            var attachments = request.Attachments ?? [];
            WriteText(json, WithFilePaths(request.Prompt, attachments.Where(item => !item.IsImage)));
            foreach (var image in attachments.Where(item => item.IsImage))
            {
                json.WriteStartObject();
                json.WriteString("type", "image");
                json.WriteString("mimeType", image.MimeType);
                json.WriteBase64String("data", await File.ReadAllBytesAsync(image.FilePath, ct));
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteText(Utf8JsonWriter json, string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return;
        json.WriteStartObject();
        json.WriteString("type", "text");
        json.WriteString("text", prompt);
        json.WriteEndObject();
    }
}
