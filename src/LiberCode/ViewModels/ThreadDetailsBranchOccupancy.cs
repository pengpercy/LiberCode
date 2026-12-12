using LiberCode.Core.Git;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public enum DetailsBranchOccupancy { Local, ThisCheckout, OtherCheckout }

public sealed partial class MainWindowViewModel
{
    private static readonly IReadOnlyDictionary<string, DetailsBranchOccupancy> EmptyBranchOccupancy =
        new Dictionary<string, DetailsBranchOccupancy>(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, DetailsBranchOccupancy> _detailsLocalBranchOccupancy = EmptyBranchOccupancy;
    private string? _detailsOccupancyDirectory;
    public IReadOnlyDictionary<string, DetailsBranchOccupancy> DetailsLocalBranchOccupancy => _detailsLocalBranchOccupancy;

    private void ShowDetailsLocalBranchOccupancy(string? directory = null,
        IReadOnlyDictionary<string, DetailsBranchOccupancy>? snapshot = null)
    {
        _detailsOccupancyDirectory = directory;
        _detailsLocalBranchOccupancy = snapshot ?? EmptyBranchOccupancy;
        OnPropertyChanged(nameof(DetailsLocalBranchOccupancy));
    }

    private void ClearDetailsOccupancyOnCheckoutChange()
    {
        if (_detailsOccupancyDirectory is not null &&
            !ProjectMachine.Local.SamePath(_detailsOccupancyDirectory, InspectorWorkingDirectory))
            ShowDetailsLocalBranchOccupancy();
    }

    internal bool DetailsLocalBranchCanSwitch(string branch) =>
        _detailsLocalBranchOccupancy.GetValueOrDefault(branch) != DetailsBranchOccupancy.OtherCheckout;

    private async Task<IReadOnlyDictionary<string, DetailsBranchOccupancy>> ReadDetailsLocalBranchOccupancyAsync(
        string directory, string currentBranch, CancellationToken token)
    {
        var checkout = await _gitWorkspace.GetRepositoryRootAsync(directory, token);
        if (checkout is null) return EmptyBranchOccupancy;
        var result = new Dictionary<string, DetailsBranchOccupancy>(StringComparer.Ordinal);
        if (currentBranch != "HEAD") result[currentBranch] = DetailsBranchOccupancy.ThisCheckout;
        foreach (var worktree in await new WorktreeManager().ListAsync(checkout, token))
        {
            if (worktree.Branch is not { Length: > 0 } branch ||
                ProjectMachine.Local.SamePath(checkout, worktree.Path) || branch == currentBranch) continue;
            result[branch] = DetailsBranchOccupancy.OtherCheckout;
        }
        return result;
    }
}
