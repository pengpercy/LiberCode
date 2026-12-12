using System.Data.Common;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    internal const string SidebarNavigationKey = "sidebar.hidden-navigation-entries";
    private SidebarNavigationPreferences _sidebarNavigation;
    private Action<string>? _writeSidebarNavigation;

    public bool ShowSidebarPullRequests
    {
        get => _sidebarNavigation.IsVisible(SidebarNavigationEntry.PullRequests);
        set => ApplySidebarNavigation(_sidebarNavigation.SetVisible(SidebarNavigationEntry.PullRequests, value));
    }
    public bool ShowSidebarIssues
    {
        get => _sidebarNavigation.IsVisible(SidebarNavigationEntry.Issues);
        set => ApplySidebarNavigation(_sidebarNavigation.SetVisible(SidebarNavigationEntry.Issues, value));
    }
    public bool ShowSidebarUsage
    {
        get => _sidebarNavigation.IsVisible(SidebarNavigationEntry.Usage);
        set => ApplySidebarNavigation(_sidebarNavigation.SetVisible(SidebarNavigationEntry.Usage, value));
    }

    public bool CanResetSidebarNavigation => _sidebarNavigation.HasHiddenEntries;
    public string SidebarNavigationCountLabel => string.Format(CultureInfo.CurrentCulture,
        UiText.T("导航入口：已启用 {0} / 3"),
        (ShowSidebarPullRequests ? 1 : 0) + (ShowSidebarIssues ? 1 : 0) + (ShowSidebarUsage ? 1 : 0));

    internal void InitializeSidebarNavigation(string? saved, Action<string>? write)
    {
        _writeSidebarNavigation = write;
        _sidebarNavigation = SidebarNavigationPreferences.Parse(saved);
        LanguageChanged += () => OnPropertyChanged(nameof(SidebarNavigationCountLabel));
        NotifySidebarNavigation();
    }

    [RelayCommand]
    private void ResetSidebarNavigation() => ApplySidebarNavigation(default);

    private void ApplySidebarNavigation(SidebarNavigationPreferences next)
    {
        if (_sidebarNavigation == next) return;
        try { _writeSidebarNavigation?.Invoke(next.Serialize()); }
        catch (DbException)
        {
            // Restore the editor's visible checkboxes to the last saved value.
            Avalonia.Threading.Dispatcher.UIThread.Post(NotifySidebarNavigation);
            return;
        }
        _sidebarNavigation = next;
        NotifySidebarNavigation();
    }

    private void NotifySidebarNavigation()
    {
        OnPropertyChanged(nameof(ShowSidebarPullRequests));
        OnPropertyChanged(nameof(ShowSidebarIssues));
        OnPropertyChanged(nameof(ShowSidebarUsage));
        OnPropertyChanged(nameof(CanResetSidebarNavigation));
        OnPropertyChanged(nameof(SidebarNavigationCountLabel));
    }
}
