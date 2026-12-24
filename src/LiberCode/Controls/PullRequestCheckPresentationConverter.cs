using System.Globalization;
using Avalonia.Data.Converters;
using LiberCode.Core.Integrations;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

/// <summary>Presentation only for the already observed selected check row.</summary>
public sealed class PullRequestCheckPresentationConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var state = value is PullRequestCheckItem check
            ? PullRequestItemViewModel.DescribeCheckDisplay(check) : PullRequestCheckDisplayState.Unknown;
        return parameter switch
        {
            "Icon" => state switch
            {
                PullRequestCheckDisplayState.Passed => "CheckIcon",
                PullRequestCheckDisplayState.Running => "ClockIcon",
                PullRequestCheckDisplayState.Failed => "CircleAlertIcon",
                PullRequestCheckDisplayState.Cancelled => "CloseIcon",
                _ => "CircleDashedIcon"
            },
            "Success" => state == PullRequestCheckDisplayState.Passed,
            "Warning" => state == PullRequestCheckDisplayState.Running,
            "Danger" => state == PullRequestCheckDisplayState.Failed,
            "Raw" => value is PullRequestCheckItem raw
                ? raw.Conclusion.Length == 0 ? raw.Status : raw.Status + " · " + raw.Conclusion
                : "",
            _ => UiText.T(state switch
            {
                PullRequestCheckDisplayState.Passed => "检查通过",
                PullRequestCheckDisplayState.Running => "正在运行",
                PullRequestCheckDisplayState.Failed => "检查失败",
                PullRequestCheckDisplayState.Cancelled => "已取消",
                _ => "未知"
            })
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
