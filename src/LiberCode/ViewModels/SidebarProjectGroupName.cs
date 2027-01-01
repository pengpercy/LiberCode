using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public partial class MainWindowViewModel
{
    // This is a passive row label only. The original first member of the
    // highest existing pin tier remains authoritative outside one unambiguous
    // ordinary local checkout; no project identity or destination is changed.
    private string? SidebarProjectGroupName(ThreadRecord thread, ProjectOption project)
    {
        if (project.CheckoutIdentity is not { } checkout) return null;
        var groupKey = project.GroupKey;
        var admitted = !IsImportedPreview && !IsScheduledWorker &&
            thread.DeviceLabel == Environment.MachineName && thread.InteractionMode == InteractionMode.Default &&
            thread.ImportedConversation is null && thread.LocalSideChatParentId is null &&
            thread.ForkedFrom is null && !thread.IsBorrowedWorktree &&
            !project.IsRemote && !project.IsArchived && project.Id != ScratchProjectId &&
            IsLocalProjectDevice(project.Device) && project.Configuration.CheckoutGrouping == "repository" &&
            !string.IsNullOrWhiteSpace(checkout.Repository) && IsCanonicalSlashRoot(checkout.CheckoutRoot);

        ProjectOption? first = null;
        ProjectOption? root = null;
        var memberIds = admitted ? new HashSet<string>(StringComparer.Ordinal) : null;
        var containsProject = false;
        foreach (var member in Projects)
        {
            if (member.IsArchived || member.GroupKey != groupKey) continue;
            // Equivalent to the original stable descending pin sort and first.
            if (first is null || member.Configuration.Pinned && !first.Configuration.Pinned)
                first = member;

            if (!admitted) continue;
            containsProject |= ReferenceEquals(member, project);
            if (string.IsNullOrWhiteSpace(member.Id) || !memberIds!.Add(member.Id) ||
                member.IsRemote || member.Id == ScratchProjectId || !IsLocalProjectDevice(member.Device) ||
                member.Configuration.CheckoutGrouping != "repository" ||
                member.CheckoutIdentity is not { } identity || identity.Repository != checkout.Repository ||
                identity.CheckoutRoot != checkout.CheckoutRoot ||
                identity.LocalCommonDirectory != checkout.LocalCommonDirectory ||
                !MatchesObservedCheckoutLocation(member.Location, checkout.CheckoutRoot, identity.RelativePath))
            {
                admitted = false;
                continue;
            }

            if (identity.RelativePath != "") continue;
            if (root is not null)
            {
                admitted = false;
                continue;
            }
            root = member;
        }

        return admitted && containsProject && root is not null && first is not null &&
            root.Configuration.Pinned == first.Configuration.Pinned ? root.Name : first?.Name;
    }

    private static bool IsLocalProjectDevice(string device) =>
        device == "local" || device == Environment.MachineName;

    // Git's observed prefix is slash-delimited. Accept only exact canonical
    // lexical locations already present in memory; never normalize, resolve,
    // probe or open a path. Other platform forms keep the old label.
    private static bool IsCanonicalSlashRoot(string root) =>
        root is { Length: > 0 and <= 4096 } && root[0] == '/' &&
        (root.Length == 1 || IsCanonicalSlashRelative(root.AsSpan(1)));

    private static bool MatchesObservedCheckoutLocation(string location, string root, string? relative)
    {
        if (relative is null) return false;
        if (relative.Length == 0) return location == root;
        return relative.Length <= 4096 && IsCanonicalSlashRelative(relative.AsSpan()) &&
            location == (root == "/" ? root : root + "/") + relative;
    }

    private static bool IsCanonicalSlashRelative(ReadOnlySpan<char> value)
    {
        while (!value.IsEmpty)
        {
            var slash = value.IndexOf('/');
            var segment = slash < 0 ? value : value[..slash];
            if (segment.IsEmpty || segment.SequenceEqual(".") || segment.SequenceEqual("..")) return false;
            foreach (var character in segment)
                if (character == '\\' || char.IsControl(character)) return false;
            if (slash < 0) return true;
            value = value[(slash + 1)..];
        }
        return false;
    }
}
