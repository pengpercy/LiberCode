using Avalonia.Controls;
using Avalonia.Interactivity;
using LiberCode.Helpers;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public sealed partial class DesktopStartupRecoveryWindow : Window
{
    private bool _canRetry;

    public DesktopStartupRecoveryWindow() => InitializeComponent();

    internal event Action? RetryRequested;
    internal event Action? ExitRequested;

    internal void Present(StartupStorageFailure cause)
    {
        _canRetry = cause != StartupStorageFailure.Incompatible;
        StartupRecoveryReason.Text = cause switch
        {
            StartupStorageFailure.Busy => UiText.T("工作区数据库正在被占用。释放数据库锁后重试。"),
            StartupStorageFailure.Incompatible => UiText.T("当前版本无法打开此工作区数据库。请使用与该数据库兼容的 LiberCode 版本。"),
            _ => UiText.T("无法读取或写入工作区数据库。请检查本机存储和访问权限后重试。")
        };
        RetryStartupRecovery.IsVisible = _canRetry;
        RetryStartupRecovery.IsEnabled = _canRetry;
    }

    internal void SetAttempting(bool attempting) => RetryStartupRecovery.IsEnabled = _canRetry && !attempting;
    private void RetryClick(object? sender, RoutedEventArgs args) => RetryRequested?.Invoke();
    private void ExitClick(object? sender, RoutedEventArgs args) => ExitRequested?.Invoke();
}
