using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiberCode.Core.Orchestration;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SidebarActiveGroupFoldKey(string ProjectId, Guid GroupId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SidebarActiveGroupFoldState(int Version, Guid Revision, SidebarActiveGroupFoldKey[] Collapsed);

/// <summary>Only the user's explicit local presentation choice, not group membership.</summary>
public static class SidebarActiveGroupFold
{
    public const string Key = "sidebar.active-conversation-group-folds.v1";
    private const int Limit = 200;
    private const int MaxBytes = 65536;

    public static bool TryRead(string? raw, out SidebarActiveGroupFoldState state)
    {
        state = new(1, Guid.Empty, []);
        if (raw is null) return true;
        if (raw.Length is 0 or > MaxBytes || Encoding.UTF8.GetByteCount(raw) > MaxBytes) return false;
        try
        {
            using var json = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 4 });
            if (json.RootElement.ValueKind != JsonValueKind.Object || HasDuplicateFields(json.RootElement)) return false;
            var parsed = json.RootElement.Deserialize(SidebarActiveGroupFoldJson.Default.SidebarActiveGroupFoldState);
            if (parsed is not { Version: 1, Collapsed.Length: <= Limit } || parsed.Revision == Guid.Empty ||
                parsed.Collapsed.Any(x => !IsValid(x)) || parsed.Collapsed.Distinct().Count() != parsed.Collapsed.Length)
                return false;
            state = parsed;
            return true;
        }
        catch (JsonException) { return false; }
    }

    public static string? Change(string? raw, Guid expectedRevision, SidebarActiveGroupFoldKey group, bool collapsed)
    {
        if (!IsValid(group) || !TryRead(raw, out var state) || state.Revision != expectedRevision ||
            state.Collapsed.Contains(group) == collapsed) return null;
        SidebarActiveGroupFoldKey[] values = collapsed
            ? state.Collapsed.Append(group).TakeLast(Limit).ToArray()
            : state.Collapsed.Where(existing => existing != group).ToArray();
        var encoded = JsonSerializer.Serialize(new SidebarActiveGroupFoldState(1, Guid.NewGuid(), values),
            SidebarActiveGroupFoldJson.Default.SidebarActiveGroupFoldState);
        return Encoding.UTF8.GetByteCount(encoded) <= MaxBytes ? encoded : null;
    }

    private static bool IsValid(SidebarActiveGroupFoldKey? key) =>
        key is { ProjectId.Length: > 0 and <= 256 } && key.GroupId != Guid.Empty && !key.ProjectId.Any(char.IsControl);

    private static bool HasDuplicateFields(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array) return element.EnumerateArray().Any(HasDuplicateFields);
        if (element.ValueKind != JsonValueKind.Object) return false;
        var fields = new HashSet<string>(StringComparer.Ordinal);
        return element.EnumerateObject().Any(x => !fields.Add(x.Name) || HasDuplicateFields(x.Value));
    }
}

[JsonSerializable(typeof(SidebarActiveGroupFoldState))]
internal sealed partial class SidebarActiveGroupFoldJson : JsonSerializerContext { }
