using System.Data.Common;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    internal const string ConfirmTerminalDrawerCloseKey = "client.terminal.confirmDrawerClose";
    private bool _confirmTerminalDrawerClose = true;
    private Action<string>? _writeTerminalDrawerClose;

    public bool ConfirmTerminalDrawerClose
    {
        get => _confirmTerminalDrawerClose;
        set
        {
            if (_confirmTerminalDrawerClose == value) return;
            try { _writeTerminalDrawerClose?.Invoke(value ? "true" : "false"); }
            catch (DbException)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(ConfirmTerminalDrawerClose)));
                return;
            }

            _confirmTerminalDrawerClose = value;
            OnPropertyChanged();
        }
    }

    internal void InitializeTerminalDrawerClose(string? saved, Action<string>? write)
    {
        _confirmTerminalDrawerClose = saved != "false";
        _writeTerminalDrawerClose = write;
    }
}
