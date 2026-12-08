using Avalonia.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private LocalWorkflowWindow? _localWorkflow;
    private async void OpenLocalWorkflow()
    {
        if (_workspace?.LocalWorkflowDatabase is not { } database) return;
        if (_localWorkflow is { } existing)
        {
            existing.Activate();
            return;
        }
        var previous = FocusManager?.GetFocusedElement() as Control;
        try
        {
            var store = new SqliteWorkflowDesktopStore(database);
            store.MarkInterrupted();
            _localWorkflow = new LocalWorkflowWindow(store);
            await _localWorkflow.ShowDialog(this);
        }
        catch (Exception)
        {
            var failure = new Window
            {
                Title = UiText.T("本地工作流"), Width = 370, Height = 130,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new TextBlock
                {
                    Text = UiText.T("无法打开本地工作流数据库。"), Margin = new Avalonia.Thickness(16),
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap
                }
            };
            if (IsVisible) await failure.ShowDialog(this);
        }
        finally
        {
            _localWorkflow = null;
            if (previous is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true }) previous.Focus();
        }
    }
}
