using LiberCode.Core.Processes;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly LinuxZedDiscovery _zedDiscovery = new(LinuxZedEditor.IsZedAsync);
    private string? _linuxZedExecutable;
    private int _externalEditorScan;

    public bool CanChooseLinuxZed => _linuxZedExecutable is not null;

    private void PublishLinuxZed(string? executable)
    {
        _linuxZedExecutable = executable;
        OnPropertyChanged(nameof(CanChooseLinuxZed));
        OnPropertyChanged(nameof(CanChooseDetailsZed));
    }

    internal async Task RefreshExternalEditorChoicesAsync()
    {
        if (IsDetailsRemoteEditor) return;
        var scan = ++_externalEditorScan;
        if (OperatingSystem.IsMacOS() || WebStormHostForFixture is not null)
        {
            PublishLinuxZed(null);
            _webStorm = null;
            OnPropertyChanged(nameof(CanChooseWebStorm));
            await RefreshWebStormAsync(scan);
            return;
        }
        if (!OperatingSystem.IsLinux()) return;

        var lookup = LinuxZedEditor.FindAsync(_zedDiscovery, _hostLifetime.Token);
        if (!lookup.IsCompletedSuccessfully) PublishLinuxZed(null);
        var result = await lookup;
        if (scan != _externalEditorScan || _hostLifetime.IsCancellationRequested) return;
        PublishLinuxZed(result);
    }

    private async Task OpenInLinuxZedAsync(string path)
    {
        if (_linuxZedExecutable is not { } executable) return;
        var scan = _externalEditorScan;
        if (await LinuxZedEditor.OpenAsync(executable, path, _hostLifetime.Token)) return;
        if (scan != _externalEditorScan || _linuxZedExecutable != executable || _hostLifetime.IsCancellationRequested) return;
        _zedDiscovery.Invalidate();
        PublishLinuxZed(null);
    }
}
