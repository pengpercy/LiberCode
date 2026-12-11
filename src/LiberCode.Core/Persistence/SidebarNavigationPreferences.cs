using System.Globalization;

namespace LiberCode.Core.Persistence;

public enum SidebarNavigationEntry { PullRequests = 1, Issues = 2, Usage = 4 }

/// <summary>The three optional desktop shortcuts; the rest of sidebar navigation is not configurable here.</summary>
public readonly record struct SidebarNavigationPreferences
{
    private readonly int _hidden;
    private SidebarNavigationPreferences(int hidden) => _hidden = hidden;
    public bool HasHiddenEntries => _hidden != 0;

    public static SidebarNavigationPreferences Parse(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var mask) && mask is >= 0 and <= 7
            ? new(mask) : default;

    public string Serialize() => _hidden.ToString(CultureInfo.InvariantCulture);

    public bool IsVisible(SidebarNavigationEntry entry) => IsKnown(entry) && (_hidden & (int)entry) == 0;

    public SidebarNavigationPreferences SetVisible(SidebarNavigationEntry entry, bool visible) =>
        !IsKnown(entry) ? this : new(visible ? _hidden & ~(int)entry : _hidden | (int)entry);

    private static bool IsKnown(SidebarNavigationEntry entry) =>
        entry is SidebarNavigationEntry.PullRequests or SidebarNavigationEntry.Issues or SidebarNavigationEntry.Usage;
}
