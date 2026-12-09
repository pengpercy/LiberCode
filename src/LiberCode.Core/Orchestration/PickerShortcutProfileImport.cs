using System.Text;
using System.Text.Json;

namespace LiberCode.Core.Orchestration;

public enum PickerShortcutImportStatus
{
    Ready, NoChanges, InvalidJson, TooLarge, UnsupportedRule, UnknownAction, DuplicateAction,
    InvalidBinding, ReservedBinding, Conflict, Applied, Undone, BaselineChanged, InvalidReceipt, StorageUnavailable
}

public sealed record PickerShortcutImportChange(string Command, string? Before, string After);
public sealed record PickerShortcutImportPreview(PickerShortcutImportStatus Status, PickerShortcutImportPlan? Plan = null,
    string? Command = null, string? ConflictingCommand = null);

/// <summary>Opaque preview/undo receipt for one local settings store.</summary>
public sealed class PickerShortcutImportPlan
{
    internal PickerShortcutImportPlan(string store, Dictionary<string, string?> before, Dictionary<string, string?> after,
        PickerShortcutImportChange[] changes)
    {
        Store = store;
        Before = before;
        After = after;
        Changes = Array.AsReadOnly(changes);
    }

    public IReadOnlyList<PickerShortcutImportChange> Changes { get; }
    internal string Store { get; }
    internal string DefaultsSignature { get; } = ModelPickerShortcuts.DefaultsSignature;
    internal IReadOnlyDictionary<string, string?> Before { get; }
    internal IReadOnlyDictionary<string, string?> After { get; }

    private int _state;
    internal bool StartApply() => Interlocked.CompareExchange(ref _state, 1, 0) == 0;
    internal void MarkApplied() => Volatile.Write(ref _state, 2);
    internal bool StartUndo() => Interlocked.CompareExchange(ref _state, 3, 2) == 2;
}

/// <summary>
/// Strict subset of T3's command/key array for the existing picker profile.
/// Conditional expressions are rejected, not silently broadened.
/// </summary>
public static class PickerShortcutProfileImport
{
    public const int MaxBytes = 8 * 1_024;
    public const int MaxKeyLength = 64;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly HashSet<string> Known = ModelPickerShortcuts.Defaults
        .Select(row => row.Command).ToHashSet(StringComparer.Ordinal);

    internal static PickerShortcutImportStatus Read(ReadOnlyMemory<byte> utf8, out Dictionary<string, string> entries)
    {
        entries = new(StringComparer.Ordinal);
        if (utf8.Length > MaxBytes) return PickerShortcutImportStatus.TooLarge;
        if (utf8.Span.StartsWith("\uFEFF"u8)) utf8 = utf8[3..];

        try
        {
            _ = StrictUtf8.GetCharCount(utf8.Span);
            using var document = JsonDocument.Parse(utf8, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array) return PickerShortcutImportStatus.InvalidJson;
            if (root.GetArrayLength() > Known.Count) return PickerShortcutImportStatus.TooLarge;
            foreach (var rule in root.EnumerateArray())
            {
                if (rule.ValueKind != JsonValueKind.Object) return PickerShortcutImportStatus.UnsupportedRule;
                string? command = null, key = null;
                foreach (var property in rule.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String) return PickerShortcutImportStatus.UnsupportedRule;
                    if (property.NameEquals("command") && command is null) command = property.Value.GetString();
                    else if (property.NameEquals("key") && key is null) key = property.Value.GetString();
                    else return PickerShortcutImportStatus.UnsupportedRule;
                }
                if (command is null || key is null) return PickerShortcutImportStatus.UnsupportedRule;
                if (!Known.Contains(command)) return PickerShortcutImportStatus.UnknownAction;
                if (key.Length > MaxKeyLength || key.Any(char.IsControl) || string.IsNullOrWhiteSpace(key))
                    return PickerShortcutImportStatus.InvalidBinding;
                if (!entries.TryAdd(command, key.Trim())) return PickerShortcutImportStatus.DuplicateAction;
            }
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            return PickerShortcutImportStatus.InvalidJson;
        }
        return entries.Count == 0 ? PickerShortcutImportStatus.NoChanges : PickerShortcutImportStatus.Ready;
    }
}
