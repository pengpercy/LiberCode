using System.Data.Common;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    internal const string AssistantProgressAnnouncementsKey = "accessibility.announce-assistant-progress";
    private bool _announceAssistantProgress;
    private Action<string>? _writeAssistantProgressAnnouncements;

    public bool AnnounceAssistantProgress
    {
        get => _announceAssistantProgress;
        set
        {
            if (_announceAssistantProgress == value) return;
            try { _writeAssistantProgressAnnouncements?.Invoke(value ? "true" : "false"); }
            catch (DbException)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(AnnounceAssistantProgress)));
                return;
            }
            _announceAssistantProgress = value;
            OnPropertyChanged();
        }
    }

    internal void InitializeAssistantProgressAnnouncements(string? saved, Action<string>? write)
    {
        _announceAssistantProgress = saved == "true";
        _writeAssistantProgressAnnouncements = write;
    }
}
