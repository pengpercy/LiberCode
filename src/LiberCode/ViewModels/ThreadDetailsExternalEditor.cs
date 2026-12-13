using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private string? _linuxZedExecutable;
    private int _externalEditorScan;

    public bool CanChooseLinuxZed => _linuxZedExecutable is not null;

    internal async Task RefreshExternalEditorChoicesAsync()
    {
        if (IsDetailsRemoteEditor) return;
        var scan = ++_externalEditorScan;
        _linuxZedExecutable = null;
        OnPropertyChanged(nameof(CanChooseLinuxZed));
        OnPropertyChanged(nameof(CanChooseDetailsZed));
        if (OperatingSystem.IsMacOS() || WebStormHostForFixture is not null)
        {
            _webStorm = null;
            OnPropertyChanged(nameof(CanChooseWebStorm));
            await RefreshWebStormAsync(scan);
            return;
        }
        if (!OperatingSystem.IsLinux()) return;

        var result = await LinuxZedEditor.FindAsync(_hostLifetime.Token);
        if (scan != _externalEditorScan || _hostLifetime.IsCancellationRequested) return;
        _linuxZedExecutable = result;
        OnPropertyChanged(nameof(CanChooseLinuxZed));
        OnPropertyChanged(nameof(CanChooseDetailsZed));
    }

    private async Task OpenInLinuxZedAsync(string path)
    {
        if (_linuxZedExecutable is not { } executable) return;
        if (await LinuxZedEditor.OpenAsync(executable, path, _hostLifetime.Token)) return;
        if (_linuxZedExecutable != executable || _hostLifetime.IsCancellationRequested) return;
        _linuxZedExecutable = null;
        OnPropertyChanged(nameof(CanChooseLinuxZed));
        OnPropertyChanged(nameof(CanChooseDetailsZed));
    }
}
