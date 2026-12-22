using System.Data.Common;
using System.Text;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal const string InspectorPullRequestSavedViewsSetting = "inspector.pullRequests.savedViews";
    private const int MaxSavedPrViews = 16;
    private const int MaxSavedPrViewName = 64;
    private const int MaxSavedPrViewQuery = 160;
    private const int MaxSavedPrViewSetting = 64 * 1024;
    private const string SavedPrViewFormat = "v1";
    private static readonly UTF8Encoding SavedPrViewUtf8 = new(false, true);

    internal sealed record PullRequestSavedView(string Name, string Query, bool OnlyPassingOrUnknownChecks);

    internal sealed record InspectorPullRequestSavedViewMenu(ProjectOption Project, string ThreadId, string Checkout,
        int Request, long Visit, long ViewEpoch, string Repository, string Query, bool OnlyPassingOrUnknownChecks,
        IReadOnlyList<PullRequestSavedView> Presets);

    internal InspectorPullRequestSavedViewMenu? CaptureInspectorPullRequestSavedViewMenu()
    {
        if (PersistentEngine is not { } store || !CanUseInspectorPullRequestSavedViews ||
            _pullRequestNumberRepository is not { } loaded || CurrentProject is not { } project)
            return null;
        try
        {
            if (!TryDecodeSavedPrViews(store.ReadSetting(InspectorPullRequestSavedViewsSetting), out var presets))
                return null;
            var owner = loaded.Owner;
            var menu = new InspectorPullRequestSavedViewMenu(project, owner.ThreadId, owner.Checkout, owner.Request,
                owner.Visit, owner.ViewEpoch, loaded.Route, PullRequestQuery, OnlyPassingOrUnknownChecks, presets.AsReadOnly());
            return OwnsInspectorPullRequestSavedViewMenu(menu) ? menu : null;
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal bool TrySaveInspectorPullRequestView(InspectorPullRequestSavedViewMenu menu, string name)
    {
        if (PersistentEngine is not { } store || !OwnsInspectorPullRequestSavedViewMenu(menu) ||
            PullRequestQuery != menu.Query || OnlyPassingOrUnknownChecks != menu.OnlyPassingOrUnknownChecks)
            return false;
        var preset = new PullRequestSavedView(name.Trim(), menu.Query, menu.OnlyPassingOrUnknownChecks);
        if (!IsValidSavedPrView(preset)) return false;
        try
        {
            if (!store.TryTransformSetting(InspectorPullRequestSavedViewsSetting, raw =>
                {
                    if (!TryDecodeSavedPrViews(raw, out var presets) || presets.Count == MaxSavedPrViews ||
                        presets.Any(existing => string.Equals(existing.Name, preset.Name, StringComparison.OrdinalIgnoreCase)))
                        return null;
                    presets.Add(preset);
                    return EncodeSavedPrViews(presets);
                }, timeoutSeconds: 1))
                return false;
            return TryDecodeSavedPrViews(store.ReadSetting(InspectorPullRequestSavedViewsSetting), out var saved) &&
                saved.Contains(preset);
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal bool TryUpdateInspectorPullRequestView(InspectorPullRequestSavedViewMenu menu, PullRequestSavedView view)
    {
        // Updating saves the live filter pair seen when this popup opened. If
        // the underlying owner or either filter moved, require a fresh popup.
        if (PullRequestQuery != menu.Query || OnlyPassingOrUnknownChecks != menu.OnlyPassingOrUnknownChecks)
            return false;
        var replacement = view with { Query = menu.Query, OnlyPassingOrUnknownChecks = menu.OnlyPassingOrUnknownChecks };
        return replacement != view && IsValidSavedPrView(replacement) && TryChangeSavedPrView(menu, view, replacement);
    }

    internal bool TryRenameInspectorPullRequestView(InspectorPullRequestSavedViewMenu menu, PullRequestSavedView view, string name)
    {
        var replacement = view with { Name = name.Trim() };
        return IsValidSavedPrView(replacement) && TryChangeSavedPrView(menu, view, replacement);
    }

    internal bool TryDeleteInspectorPullRequestView(InspectorPullRequestSavedViewMenu menu, PullRequestSavedView view) =>
        TryChangeSavedPrView(menu, view, replacement: null);

    private bool TryChangeSavedPrView(InspectorPullRequestSavedViewMenu menu, PullRequestSavedView view, PullRequestSavedView? replacement)
    {
        if (PersistentEngine is not { } store || !OwnsInspectorPullRequestSavedViewMenu(menu) ||
            !menu.Presets.Any(preset => ReferenceEquals(preset, view))) return false;
        try
        {
            string? written = null;
            if (!store.TryTransformSetting(InspectorPullRequestSavedViewsSetting, raw =>
                {
                    if (!TryDecodeSavedPrViews(raw, out var latest)) return null;
                    // Match the full loaded record, not its display name alone:
                    // another window may have edited that name or the saved filters.
                    var selected = latest.IndexOf(view);
                    if (selected < 0) return null;
                    if (replacement is null)
                        latest.RemoveAt(selected);
                    else
                    {
                        if (latest.Where((_, index) => index != selected).Any(existing =>
                            string.Equals(existing.Name, replacement.Name, StringComparison.OrdinalIgnoreCase))) return null;
                        latest[selected] = replacement;
                    }
                    return written = EncodeSavedPrViews(latest);
                }, timeoutSeconds: 1))
                return false;

            // The serialized readback also covers every untouched sibling,
            // including a peer's edits that were already committed at lock time.
            return written is not null &&
                string.Equals(store.ReadSetting(InspectorPullRequestSavedViewsSetting), written, StringComparison.Ordinal);
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal bool TryApplyInspectorPullRequestView(InspectorPullRequestSavedViewMenu menu, PullRequestSavedView view)
    {
        if (PersistentEngine is not { } store || !OwnsInspectorPullRequestSavedViewMenu(menu) ||
            !menu.Presets.Any(preset => ReferenceEquals(preset, view)))
            return false;
        try
        {
            if (!TryDecodeSavedPrViews(store.ReadSetting(InspectorPullRequestSavedViewsSetting), out var saved) ||
                !saved.Contains(view) || !OwnsInspectorPullRequestSavedViewMenu(menu)) return false;
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException)
        {
            return false;
        }

        var editQuery = PullRequestQuery != view.Query;
        var editChecks = OnlyPassingOrUnknownChecks != view.OnlyPassingOrUnknownChecks;
        if (!editQuery && !editChecks) return true;
        if (editQuery) OnPropertyChanging(nameof(PullRequestQuery));
        if (editChecks) OnPropertyChanging(nameof(OnlyPassingOrUnknownChecks));
        // Set both fields before either notification, so the mounted list sees
        // exactly one complete projection rather than applying an intermediate filter.
        _pullRequestQuery = view.Query;
        _onlyPassingOrUnknownChecks = view.OnlyPassingOrUnknownChecks;
        if (editQuery)
        {
            OnPullRequestQueryChanged(view.Query);
            OnPropertyChanged(nameof(PullRequestQuery));
        }
        if (editChecks)
        {
            if (!editQuery) OnOnlyPassingOrUnknownChecksChanged(view.OnlyPassingOrUnknownChecks);
            OnPropertyChanged(nameof(OnlyPassingOrUnknownChecks));
        }
        OnPropertyChanged(nameof(VisibleInspectorPullRequests));
        OnPropertyChanged(nameof(NoMatchingPullRequests));
        return true;
    }

    internal bool CanUseInspectorPullRequestSavedViews => PersistentEngine is not null &&
        !IsStaticPreview && !IsImportedPreview && !IsOverlayOpen && !IsSettingsOpen && !IsModelPickerOpen &&
        IsPullRequestListVisible && !_showingOfflinePullRequestList && InspectorRecentPullRequests.Count > 0 &&
        !_hostLifetime.IsCancellationRequested && _pullRequestNumberRepository is { } loaded &&
        CurrentPullRequestNumberLookupOwner() == loaded.Owner;

    internal bool OwnsInspectorPullRequestSavedViewMenu(InspectorPullRequestSavedViewMenu menu) =>
        CanUseInspectorPullRequestSavedViews && ReferenceEquals(menu.Project, CurrentProject) &&
        _pullRequestNumberRepository is { } loaded && loaded.Owner.Request == menu.Request &&
        loaded.Owner.Visit == menu.Visit && loaded.Owner.ViewEpoch == menu.ViewEpoch &&
        loaded.Owner.ThreadId == menu.ThreadId && loaded.Route == menu.Repository &&
        ProjectWorkspace.PathComparer.Equals(loaded.Owner.Checkout, menu.Checkout);

    private static bool IsValidSavedPrView(PullRequestSavedView preset)
    {
        if (preset.Name.Length is < 1 or > MaxSavedPrViewName || preset.Name.Trim() != preset.Name ||
            preset.Name.Any(char.IsControl) || preset.Query.Length > MaxSavedPrViewQuery || preset.Query.Any(char.IsControl))
            return false;
        try
        {
            // Refuse invalid Unicode instead of losing bytes on round trip.
            _ = SavedPrViewUtf8.GetByteCount(preset.Name);
            _ = SavedPrViewUtf8.GetByteCount(preset.Query);
            return true;
        }
        catch (EncoderFallbackException) { return false; }
    }

    private static string EncodeSavedPrViews(IEnumerable<PullRequestSavedView> presets)
    {
        var output = new StringBuilder(SavedPrViewFormat);
        foreach (var preset in presets)
            output.Append('\n').Append(Encode(preset.Name)).Append('\t').Append(Encode(preset.Query)).Append('\t')
                .Append(preset.OnlyPassingOrUnknownChecks ? '1' : '0');
        return output.ToString();

        static string Encode(string field) => Convert.ToBase64String(SavedPrViewUtf8.GetBytes(field));
    }

    private static bool TryDecodeSavedPrViews(string? raw, out List<PullRequestSavedView> presets)
    {
        presets = [];
        if (raw is null) return true;
        if (raw.Length > MaxSavedPrViewSetting) return false;
        var rows = raw.Split('\n');
        if (rows[0] != SavedPrViewFormat || rows.Length > MaxSavedPrViews + 1) return false;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var row in rows.Skip(1))
            {
                if (row.Split('\t') is not [var name, var query, var checks] || checks is not ("0" or "1")) return false;
                var preset = new PullRequestSavedView(Decode(name), Decode(query), checks == "1");
                if (!IsValidSavedPrView(preset) || !names.Add(preset.Name)) return false;
                presets.Add(preset);
            }
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException) { return false; }
        // Only canonical bytes pass. Convert.FromBase64String otherwise tolerates whitespace.
        return string.Equals(raw, EncodeSavedPrViews(presets), StringComparison.Ordinal);

        static string Decode(string field) => SavedPrViewUtf8.GetString(Convert.FromBase64String(field));
    }
}
