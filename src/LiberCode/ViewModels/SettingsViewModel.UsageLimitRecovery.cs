using System.ComponentModel;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string UsageLimitSettingsPage = "General";
    private const string UsageLimitSettingsGroup = "用量限制";
    private const string AutoResumeLimitedThreadsRow = "限额重置后自动继续";
    private const string SnoozeLimitedThreadsRow = "休眠至限额重置";
    private const string AutoResumeLimitedThreadsKey = "autoResumeLimitedThreads";
    private const string SnoozeLimitedThreadsKey = "snoozeLimitedThreads";

    private Action<string, string>? _saveUsageLimitPreference;
    private bool _readingUsageLimitPreferences;

    public event Action? UsageLimitRecoveryPreferencesChanged;

    public bool AutoResumeLimitedThreads
    {
        get => FindDeviceRow(UsageLimitSettingsPage, AutoResumeLimitedThreadsRow).IsEnabled;
        set => FindDeviceRow(UsageLimitSettingsPage, AutoResumeLimitedThreadsRow).IsEnabled = value;
    }

    public bool SnoozeLimitedThreads
    {
        get => FindDeviceRow(UsageLimitSettingsPage, SnoozeLimitedThreadsRow).IsEnabled;
        set => FindDeviceRow(UsageLimitSettingsPage, SnoozeLimitedThreadsRow).IsEnabled = value;
    }

    internal void BindUsageLimitRecoveryPreferences(Func<string, string?> read, Action<string, string> write)
    {
        _readingUsageLimitPreferences = true;
        try
        {
            AutoResumeLimitedThreads = ReadSwitch(read(AutoResumeLimitedThreadsKey));
            SnoozeLimitedThreads = ReadSwitch(read(SnoozeLimitedThreadsKey));
            _saveUsageLimitPreference = write;
        }
        finally { _readingUsageLimitPreferences = false; }

        static bool ReadSwitch(string? value) => bool.TryParse(value, out var enabled) && enabled;
    }

    private void InitializeUsageLimitRecoveryRows()
    {
        Listen(AutoResumeLimitedThreadsRow, AutoResumeLimitedThreadsKey, nameof(AutoResumeLimitedThreads));
        Listen(SnoozeLimitedThreadsRow, SnoozeLimitedThreadsKey, nameof(SnoozeLimitedThreads));

        void Listen(string rowName, string key, string property)
        {
            var row = FindDeviceRow(UsageLimitSettingsPage, rowName);
            row.PropertyChanged += (_, args) => SaveChange(row, key, property, args);
        }
    }

    private void SaveChange(SettingRowViewModel row, string key, string property, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(SettingRowViewModel.IsEnabled)) return;
        OnPropertyChanged(property);
        if (_readingUsageLimitPreferences) return;
        _saveUsageLimitPreference?.Invoke(key, row.IsEnabled ? "true" : "false");
        UsageLimitRecoveryPreferencesChanged?.Invoke();
    }
}
