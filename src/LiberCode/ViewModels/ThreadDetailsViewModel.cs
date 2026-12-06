using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Git;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private int _detailsRefreshVersion;

    public ObservableCollection<string> DetailsBranches { get; } = [];
    public ObservableCollection<PullRequestItemViewModel> VisibleDetailsPullRequests { get; } = [];
    private List<PullRequestItemViewModel> _allDetailsPullRequests = [];

    public string DetailsHostName =>
        ActiveThread?.DeviceLabel is { Length: > 0 } label && !string.Equals(label, "local", StringComparison.OrdinalIgnoreCase)
            ? label
            : Environment.MachineName;

    [ObservableProperty]
    private string _detailsBranchName = "main";

    [ObservableProperty]
    private bool _isDetailsGitAvailable;

    [ObservableProperty]
    private string _detailsCompareRefLabel = "对比 origin/main";

    [ObservableProperty]
    private string _detailsAddedLabel = "+0";

    [ObservableProperty]
    private string _detailsRemovedLabel = "-0";

    [ObservableProperty]
    private bool _isDetailsPullRequestsExpanded;

    [ObservableProperty]
    private string _detailsGitFeedback = "";

    public bool HasDetailsPullRequests => _allDetailsPullRequests.Count > 0;
    public bool HasMoreDetailsPullRequests => _allDetailsPullRequests.Count > 1;
    public string DetailsMorePullRequestsLabel => IsDetailsPullRequestsExpanded
        ? UiText.T("收起")
        : string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.T("再显示 {0} 个"), Math.Max(0, _allDetailsPullRequests.Count - 1));

    public void RefreshThreadDetails()
    {
        OnPropertyChanged(nameof(DetailsHostName));
        if (IsStaticPreview || CurrentProject?.IsRemote == true)
        {
            IsDetailsGitAvailable = false;
            return;
        }

        var root = InspectorWorkingDirectory;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            IsDetailsGitAvailable = false;
            return;
        }

        var version = ++_detailsRefreshVersion;
        _ = Task.Run(() => LoadThreadDetailsGitAndPrAsync(root, version));
    }

    private async Task LoadThreadDetailsGitAndPrAsync(string root, int version)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var branch = await _gitWorkspace.GetCurrentBranchAsync(root, timeout.Token);
            if (string.IsNullOrWhiteSpace(branch))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (version == _detailsRefreshVersion) IsDetailsGitAvailable = false;
                });
                return;
            }

            var branches = await ListLocalBranchesAsync(root, timeout.Token);
            var diffs = await _gitWorkspace.GetWorkspaceFileDiffsAsync(root, timeout.Token);
            var added = diffs.Sum(d => d.AddedLines);
            var removed = diffs.Sum(d => d.RemovedLines);

            Dispatcher.UIThread.Post(() =>
            {
                if (version != _detailsRefreshVersion) return;
                IsDetailsGitAvailable = true;
                DetailsBranchName = branch;
                DetailsCompareRefLabel = $"{UiText.T("对比")} origin/{branch}";
                DetailsAddedLabel = $"+{added:N0}";
                DetailsRemovedLabel = $"-{removed:N0}";
                DetailsBranches.Clear();
                foreach (var b in branches) DetailsBranches.Add(b);
            });

            var (prs, _) = await _inspectorGitHub.GetRecentPullRequestsAsync(root, timeout.Token);
            Dispatcher.UIThread.Post(() =>
            {
                if (version != _detailsRefreshVersion) return;
                _allDetailsPullRequests = prs.Select(p => new PullRequestItemViewModel(p)).ToList();
                RebuildVisibleDetailsPullRequests();
            });
        }
        catch { }
    }

    private static async Task<IReadOnlyList<string>> ListLocalBranchesAsync(string root, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo("git")
            {
                WorkingDirectory = root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("branch");
            psi.ArgumentList.Add("--format=%(refname:short)");
            using var proc = Process.Start(psi);
            if (proc is null) return [];
            var output = await proc.StandardOutput.ReadToEndAsync(ct);
            await proc.WaitForExitAsync(ct);
            if (proc.ExitCode != 0) return [];
            return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        catch { return []; }
    }

    private void RebuildVisibleDetailsPullRequests()
    {
        VisibleDetailsPullRequests.Clear();
        var count = IsDetailsPullRequestsExpanded ? _allDetailsPullRequests.Count : Math.Min(1, _allDetailsPullRequests.Count);
        for (var i = 0; i < count; i++)
            VisibleDetailsPullRequests.Add(_allDetailsPullRequests[i]);
        OnPropertyChanged(nameof(HasDetailsPullRequests));
        OnPropertyChanged(nameof(HasMoreDetailsPullRequests));
        OnPropertyChanged(nameof(DetailsMorePullRequestsLabel));
    }

    [RelayCommand]
    private void ToggleMoreDetailsPullRequests()
    {
        IsDetailsPullRequestsExpanded = !IsDetailsPullRequestsExpanded;
        RebuildVisibleDetailsPullRequests();
    }

    [RelayCommand]
    private void OpenWorkspaceInEditor()
    {
        var root = InspectorWorkingDirectory;
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
            OpenPathInConfiguredEditor(root);
    }

    [RelayCommand]
    private void OpenWorkspaceInFinder()
    {
        var root = InspectorWorkingDirectory;
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
        {
            try
            {
                if (OperatingSystem.IsMacOS())
                    Process.Start(new ProcessStartInfo("open", $"\"{root}\"") { UseShellExecute = false });
                else if (OperatingSystem.IsWindows())
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{root}\"") { UseShellExecute = false });
                else
                    Process.Start(new ProcessStartInfo("xdg-open", $"\"{root}\"") { UseShellExecute = false });
            }
            catch { }
        }
    }

    [RelayCommand]
    private async Task SwitchDetailsBranchAsync(string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch) || branch == DetailsBranchName) return;
        var root = InspectorWorkingDirectory;
        if (!Directory.Exists(root)) return;
        DetailsGitFeedback = "";
        var (ok, err) = await RunQuickGitAsync(root, ["checkout", branch]);
        if (ok)
        {
            DetailsBranchName = branch;
            DetailsGitFeedback = "";
            RefreshThreadDetails();
        }
        else
        {
            DetailsGitFeedback = string.IsNullOrWhiteSpace(err) ? UiText.T("切换分支失败。") : err;
        }
    }

    [RelayCommand]
    private async Task CommitAndPushDetailsAsync()
    {
        var root = InspectorWorkingDirectory;
        if (!Directory.Exists(root)) return;
        DetailsGitFeedback = UiText.T("正在提交并推送…");
        var (addOk, addErr) = await RunQuickGitAsync(root, ["add", "-A"]);
        if (!addOk) { DetailsGitFeedback = addErr; return; }
        var (commitOk, commitErr) = await RunQuickGitAsync(root, ["commit", "-m", "chore: workspace update"]);
        if (!commitOk && !commitErr.Contains("nothing to commit", StringComparison.OrdinalIgnoreCase))
        {
            DetailsGitFeedback = commitErr;
            return;
        }
        var (pushOk, pushErr) = await RunQuickGitAsync(root, ["push"]);
        DetailsGitFeedback = pushOk ? UiText.T("已提交并推送。") : pushErr;
        RefreshThreadDetails();
    }

    [RelayCommand]
    private async Task GitPushDetailsAsync()
    {
        var root = InspectorWorkingDirectory;
        if (!Directory.Exists(root)) return;
        DetailsGitFeedback = UiText.T("正在推送…");
        var (ok, err) = await RunQuickGitAsync(root, ["push"]);
        DetailsGitFeedback = ok ? UiText.T("推送成功。") : err;
        RefreshThreadDetails();
    }

    [RelayCommand]
    private async Task GitPullDetailsAsync()
    {
        var root = InspectorWorkingDirectory;
        if (!Directory.Exists(root)) return;
        DetailsGitFeedback = UiText.T("正在拉取…");
        var (ok, err) = await RunQuickGitAsync(root, ["pull"]);
        DetailsGitFeedback = ok ? UiText.T("拉取成功。") : err;
        RefreshThreadDetails();
    }

    private static async Task<(bool Ok, string Message)> RunQuickGitAsync(string root, string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("git")
            {
                WorkingDirectory = root,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc is null) return (false, UiText.T("无法启动 git。"));
            var stdout = await proc.StandardOutput.ReadToEndAsync();
            var stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            var msg = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
            return (proc.ExitCode == 0, msg);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
