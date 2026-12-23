using System.Globalization;
using Avalonia.Data.Converters;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed class DetailsBranchOccupancyConverter : IMultiValueConverter
{
    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (parameter is "WorktreePath" or "HasWorktreePath")
        {
            var path = values is [string pathBranch, BranchOccupancySnapshot pathSnapshot]
                ? pathSnapshot.WorktreePaths.GetValueOrDefault(pathBranch) : null;
            return parameter is "HasWorktreePath" ? path is not null : path ?? "";
        }
        if (parameter is "HasThread")
            return values is [string name, BranchOccupancySnapshot snapshot] && snapshot.Targets.ContainsKey(name);
        var state = values is [string branch, IReadOnlyDictionary<string, DetailsBranchOccupancy> occupancy]
            ? occupancy.GetValueOrDefault(branch) : DetailsBranchOccupancy.Local;
        if (parameter is "CanSwitch") return state != DetailsBranchOccupancy.OtherCheckout;
        return UiText.T(state switch
        {
            DetailsBranchOccupancy.ThisCheckout => "已在此会话检出",
            DetailsBranchOccupancy.OtherCheckout => "已在其他工作树检出",
            _ => "本地分支"
        });
    }
}
