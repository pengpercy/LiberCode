using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Core.Automation;

public enum ScheduleTriggerKind
{
    Interval,
    FixedTime,
    Once,
    Webhook
}

public sealed record ScheduledTaskRecord(
    string TaskId,
    string Title,
    string Prompt,
    ScheduleTriggerKind TriggerKind,
    bool Enabled,
    long? IntervalMs = null,
    string? TimeOfDay = null,
    DateTimeOffset? RunAt = null,
    string? WebhookSecret = null,
    DateTimeOffset? LastRunAt = null);

public sealed class ScheduledTaskService
{
    private readonly ConcurrentDictionary<string, ScheduledTaskRecord> _tasks = new(StringComparer.Ordinal);

    public IReadOnlyList<ScheduledTaskRecord> List() =>
        _tasks.Values.OrderBy(t => t.Title, StringComparer.Ordinal).ToList();

    public ScheduledTaskRecord Upsert(ScheduledTaskRecord record)
    {
        var id = string.IsNullOrWhiteSpace(record.TaskId) ? $"sched:{Guid.NewGuid():N}" : record.TaskId;
        var saved = record with { TaskId = id };
        _tasks[id] = saved;
        return saved;
    }

    public bool Delete(string taskId) => _tasks.TryRemove(taskId, out _);

    public ScheduledTaskRecord? SetEnabled(string taskId, bool enabled)
    {
        if (!_tasks.TryGetValue(taskId, out var existing))
            return null;
        var updated = existing with { Enabled = enabled };
        _tasks[taskId] = updated;
        return updated;
    }

    /// <summary>
    /// Constant-time HMAC-SHA256 webhook signature verification (supports optional prefix like "sha256=").
    /// </summary>
    public static bool VerifyWebhookHmacSha256(string secret, ReadOnlySpan<byte> payload, string signatureHeader, string prefix = "sha256=")
    {
        if (string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(signatureHeader))
            return false;

        var rawSig = signatureHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? signatureHeader[prefix.Length..]
            : signatureHeader;

        var keyBytes = Encoding.UTF8.GetBytes(secret);
        Span<byte> computed = stackalloc byte[32];
        HMACSHA256.HashData(keyBytes, payload, computed);
        var expectedHex = Convert.ToHexString(computed).ToLowerInvariant();
        var actualHex = rawSig.Trim().ToLowerInvariant();

        if (expectedHex.Length != actualHex.Length)
            return false;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expectedHex),
            Encoding.ASCII.GetBytes(actualHex));
    }
}
