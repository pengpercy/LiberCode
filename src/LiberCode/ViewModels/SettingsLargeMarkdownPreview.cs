using System.Data.Common;
using Avalonia.Threading;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    internal const string AutoRenderLargeMarkdownKey = "desktop.files.auto-render-large-markdown";
    private SqliteOrchestrationEngine? _largeMarkdownPreferenceStore;
    private bool _autoRenderLargeMarkdown;

    public bool CanConfigureAutoRenderLargeMarkdown => _largeMarkdownPreferenceStore is not null;

    public bool AutoRenderLargeMarkdown
    {
        get => _autoRenderLargeMarkdown;
        set
        {
            if (value == _autoRenderLargeMarkdown) return;
            try
            {
                if (_largeMarkdownPreferenceStore is { } store &&
                    store.TryTransformSetting(AutoRenderLargeMarkdownKey, _ => value ? "true" : "false",
                        timeoutSeconds: 1))
                {
                    _autoRenderLargeMarkdown = value;
                    OnPropertyChanged();
                    return;
                }
            }
            catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException) { }
            // A failed save neither enables nor disables automatic preview.
            // Rebind after this native toggle's current event has completed.
            Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(AutoRenderLargeMarkdown)));
        }
    }

    internal void InitializeAutoRenderLargeMarkdown(SqliteOrchestrationEngine? store)
    {
        _largeMarkdownPreferenceStore = store;
        try { _autoRenderLargeMarkdown = store?.ReadSetting(AutoRenderLargeMarkdownKey) == "true"; }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException)
        {
            _autoRenderLargeMarkdown = false;
        }
    }
}
