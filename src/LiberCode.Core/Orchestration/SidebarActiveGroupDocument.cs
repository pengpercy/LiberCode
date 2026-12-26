using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiberCode.Core.Orchestration;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SidebarActiveGroup(Guid Id, string Name);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SidebarActiveGroupMember(string ThreadId, Guid GroupId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SidebarActiveGroupProject(string ProjectId, SidebarActiveGroup[] Groups, SidebarActiveGroupMember[] Members);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SidebarActiveGroupState(int Version, Guid Revision, bool Enabled, SidebarActiveGroupProject[] Projects);

/// <summary>Sidebar presentation only. No thread fields, workspace, lifecycle or ordering writes.</summary>
public static class SidebarActiveGroupDocument
{
    public const string Key = "sidebar.active-conversation-groups.v1";
    private const int Version = 1;
    private const int MaxBytes = 65536;
    private const int MaxProjects = 32;
    private const int MaxGroups = 32;
    private const int MaxMembers = 256;
    private const int MaxNameLength = 80;

    public static bool TryRead(string? raw, out SidebarActiveGroupState state)
    {
        state = new(Version, Guid.Empty, false, []);
        if (raw is null) return true;
        if (raw.Length is 0 or > MaxBytes || Encoding.UTF8.GetByteCount(raw) > MaxBytes) return false;
        try
        {
            using var json = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 8 });
            if (json.RootElement.ValueKind != JsonValueKind.Object || HasDuplicateFields(json.RootElement)) return false;
            var parsed = json.RootElement.Deserialize(SidebarActiveGroupJson.Default.SidebarActiveGroupState);
            if (parsed is null || !IsValid(parsed)) return false;
            state = parsed;
            return true;
        }
        catch (JsonException) { return false; }
    }

    // Call this from the authorized setting transform. Null means no write.
    public static string? SetEnabled(string? raw, Guid expectedRevision, bool enabled)
    {
        if (!TryRead(raw, out var state) || state.Revision != expectedRevision || state.Enabled == enabled)
            return null;
        return Save(state with { Enabled = enabled, Revision = Guid.NewGuid() });
    }

    // A name is entered on an existing row. A recognized name joins its
    // group, otherwise the first member creates the group atomically.
    public static string? Move(string? raw, Guid expectedRevision, string projectId, string threadId,
        Guid? expectedGroupId, string? targetName, Guid? targetGroupId)
    {
        if (!IsId(projectId) || !IsId(threadId) || targetName is not null && targetGroupId is not null ||
            !TryRead(raw, out var state) || !state.Enabled || state.Revision != expectedRevision)
            return null;
        var project = state.Projects.FirstOrDefault(item => item.ProjectId == projectId);
        var old = project?.Members.FirstOrDefault(member => member.ThreadId == threadId);
        if (old?.GroupId != expectedGroupId) return null;
        var groups = (project?.Groups ?? []).ToList();
        var members = (project?.Members ?? []).Where(member => member.ThreadId != threadId).ToList();
        Guid? target = targetGroupId;
        if (target is not null && !groups.Any(group => group.Id == target)) return null;
        if (targetName is not null)
        {
            if (NormalizeName(targetName) is not { } name) return null;
            target = groups.FirstOrDefault(group => StringComparer.OrdinalIgnoreCase.Equals(group.Name, name))?.Id;
            if (target is null)
            {
                if (groups.Count >= MaxGroups) return null;
                target = Guid.NewGuid();
                groups.Add(new(target.Value, name));
            }
        }
        if (old?.GroupId == target) return null;
        if (target is { } groupId)
        {
            if (members.Count >= MaxMembers) return null;
            members.Add(new(threadId, groupId));
        }
        groups.RemoveAll(group => !members.Any(member => member.GroupId == group.Id));
        var projects = state.Projects.ToList();
        if (project is not null)
        {
            var index = projects.IndexOf(project);
            if (members.Count == 0) projects.RemoveAt(index);
            else projects[index] = new(projectId, groups.ToArray(), members.ToArray());
        }
        else if (members.Count > 0)
        {
            if (projects.Count >= MaxProjects) return null;
            projects.Add(new(projectId, groups.ToArray(), members.ToArray()));
        }
        return Save(state with { Revision = Guid.NewGuid(), Projects = projects.ToArray() });
    }

    public static string? Rename(string? raw, Guid expectedRevision, string projectId, Guid groupId, string? requestedName)
    {
        if (!IsId(projectId) || groupId == Guid.Empty || requestedName is null ||
            NormalizeName(requestedName) is not { } name ||
            !TryRead(raw, out var state) || !state.Enabled || state.Revision != expectedRevision)
            return null;

        var projectIndex = Array.FindIndex(state.Projects, item => item.ProjectId == projectId);
        if (projectIndex < 0) return null;
        var project = state.Projects[projectIndex];
        var groupIndex = Array.FindIndex(project.Groups, item => item.Id == groupId);
        if (groupIndex < 0 || project.Groups[groupIndex].Name == name ||
            project.Groups.Any(group => group.Id != groupId && StringComparer.OrdinalIgnoreCase.Equals(group.Name, name)))
            return null;

        var groups = project.Groups.ToArray();
        groups[groupIndex] = groups[groupIndex] with { Name = name };
        var projects = state.Projects.ToArray();
        projects[projectIndex] = project with { Groups = groups };
        return Save(state with { Revision = Guid.NewGuid(), Projects = projects });
    }

    public static string? Dissolve(string? raw, Guid expectedRevision, string projectId, Guid groupId)
    {
        if (!IsId(projectId) || groupId == Guid.Empty || !TryRead(raw, out var state) ||
            !state.Enabled || state.Revision != expectedRevision) return null;
        var projects = state.Projects.ToList();
        var index = projects.FindIndex(item => item.ProjectId == projectId);
        if (index < 0 || !projects[index].Groups.Any(group => group.Id == groupId)) return null;

        var project = projects[index];
        var members = project.Members.Where(member => member.GroupId != groupId).ToArray();
        if (members.Length == 0) projects.RemoveAt(index);
        else projects[index] = project with
        {
            Groups = project.Groups.Where(group => group.Id != groupId).ToArray(),
            Members = members,
        };
        return Save(state with { Revision = Guid.NewGuid(), Projects = projects.ToArray() });
    }

    // Rank intents must bind the complete caller-observed document, not
    // merely its revision: an older/external settings writer could reuse a
    // revision with different members. Reuse the strict bounded canonical
    // encoding without performing any setting write.
    internal static string? CanonicalRankWitness(SidebarActiveGroupState state)
    {
        if (!IsValid(state)) return null;
        // JSON encoding can replace malformed UTF-16 with U+FFFD. Refuse
        // such caller state before encoding so an invalid ID cannot alias a
        // valid literal replacement-character ID in a persisted document.
        // This check is rank-witness-only; existing group editing semantics
        // are deliberately unchanged.
        var strictUtf8 = new UTF8Encoding(false, true);
        try
        {
            foreach (var project in state.Projects)
            {
                _ = strictUtf8.GetByteCount(project.ProjectId);
                foreach (var group in project.Groups)
                    _ = strictUtf8.GetByteCount(group.Name);
                foreach (var member in project.Members)
                    _ = strictUtf8.GetByteCount(member.ThreadId);
            }
        }
        catch (EncoderFallbackException) { return null; }
        return Save(state);
    }

    private static string? Save(SidebarActiveGroupState state)
    {
        if (!IsValid(state)) return null;
        var raw = JsonSerializer.Serialize(state, SidebarActiveGroupJson.Default.SidebarActiveGroupState);
        return raw.Length <= MaxBytes && Encoding.UTF8.GetByteCount(raw) <= MaxBytes ? raw : null;
    }

    private static bool IsValid(SidebarActiveGroupState state)
    {
        if (state.Version != Version || state.Revision == Guid.Empty || state.Projects is null ||
            state.Projects.Length > MaxProjects) return false;
        var projectIds = new HashSet<string>(StringComparer.Ordinal);
        var globallyOwnedThreads = new HashSet<string>(StringComparer.Ordinal);
        foreach (var project in state.Projects)
        {
            if (project is null || !IsId(project.ProjectId) || !projectIds.Add(project.ProjectId) ||
                project.Groups is not { Length: > 0 and <= MaxGroups } ||
                project.Members is not { Length: > 0 and <= MaxMembers }) return false;
            var groupIds = new HashSet<Guid>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in project.Groups)
                if (group is null || group.Name is null || group.Id == Guid.Empty || !groupIds.Add(group.Id) ||
                    NormalizeName(group.Name) != group.Name || !names.Add(group.Name)) return false;
            var memberIds = new HashSet<string>(StringComparer.Ordinal);
            var used = new HashSet<Guid>();
            foreach (var member in project.Members)
                if (member is null || !IsId(member.ThreadId) || !memberIds.Add(member.ThreadId) ||
                    !globallyOwnedThreads.Add(member.ThreadId) || !groupIds.Contains(member.GroupId)) return false;
                else used.Add(member.GroupId);
            if (!used.SetEquals(groupIds)) return false;
        }
        return true;
    }

    private static bool IsId(string? id) => id is { Length: > 0 and <= 256 } && !id.Any(char.IsControl);

    private static string? NormalizeName(string value)
    {
        if (value.Length > MaxNameLength * 2 || value.Any(char.IsControl)) return null;
        try
        {
            var name = value.Trim().Normalize();
            return name.Length is > 0 and <= MaxNameLength ? name : null;
        }
        catch (ArgumentException) { return null; }
    }

    private static bool HasDuplicateFields(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Array) return node.EnumerateArray().Any(HasDuplicateFields);
        if (node.ValueKind != JsonValueKind.Object) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return node.EnumerateObject().Any(property => !seen.Add(property.Name) || HasDuplicateFields(property.Value));
    }
}

[JsonSerializable(typeof(SidebarActiveGroupState))]
internal sealed partial class SidebarActiveGroupJson : JsonSerializerContext { }
