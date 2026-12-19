using System.Data.Common;
using LiberCode.Core.Composer;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private Func<string?>? _readLinuxMicrophonePreference;
    private Func<string?, string, string?>? _writeLinuxMicrophonePreference;
    private Func<CancellationToken, Task<LinuxMicrophoneInventory>> _readLinuxMicrophones =
        LinuxDictationMicrophoneReader.ReadAsync;
    private CancellationTokenSource? _linuxMicrophoneRefresh;
    private LinuxMicrophoneInventory _linuxMicrophones = LinuxMicrophoneInventory.Incomplete;
    private string? _linuxMicrophoneReceipt;
    private LinuxMicrophonePicker? _linuxMicrophoneProjection;
    private string _linuxMicrophoneFeedback = "";

    public bool HasLinuxMicrophonePicker => OperatingSystem.IsLinux() && _readLinuxMicrophonePreference is not null;
    private LinuxMicrophonePicker LinuxMicrophoneProjection => _linuxMicrophoneProjection ??=
        LinuxDictationMicrophones.Project(_linuxMicrophones,
            LinuxMicrophonePreferences.Decode(_linuxMicrophoneReceipt).Device, UiText.T("系统默认"));
    public IReadOnlyList<LinuxMicrophoneOption> LinuxMicrophoneOptions => LinuxMicrophoneProjection.Options;
    public LinuxMicrophoneOption SelectedLinuxMicrophone => LinuxMicrophoneProjection.Selected;
    public bool IsLinuxMicrophonePickerEnabled => LinuxMicrophoneProjection.IsEnabled;
    public string LinuxMicrophoneFeedback => _linuxMicrophoneFeedback.Length > 0
        ? _linuxMicrophoneFeedback
        : LinuxMicrophonePreferences.Decode(_linuxMicrophoneReceipt).Kind == LinuxMicrophonePreferenceKind.Invalid ||
          _linuxMicrophones.Status == LinuxMicrophoneInventoryStatus.Complete &&
          !LinuxMicrophoneProjection.IsPreferredTargetAvailable
            ? UiText.T("录音仍使用已保存的偏好。请选择设备，或明确应用系统默认。")
            : "";

    internal void BindLinuxMicrophonePreference(Func<string?> read, Func<string?, string, string?> write)
    {
        _readLinuxMicrophonePreference = read;
        _writeLinuxMicrophonePreference = write;
        try { _linuxMicrophoneReceipt = read(); }
        catch (DbException) { _linuxMicrophoneReceipt = "!"; }
        NotifyLinuxMicrophonePicker();
        OnPropertyChanged(nameof(HasLinuxMicrophonePicker));
    }

    internal LinuxMicrophonePreference ReadLinuxMicrophonePreference()
    {
        try { return LinuxMicrophonePreferences.Decode(_readLinuxMicrophonePreference?.Invoke()); }
        catch (DbException) { return new(LinuxMicrophonePreferenceKind.Invalid); }
    }

    internal void ConfigureLinuxMicrophoneInventory(Func<CancellationToken, Task<LinuxMicrophoneInventory>> read)
    {
        EndLinuxMicrophoneRefresh();
        _readLinuxMicrophones = read;
    }

    internal async Task RefreshLinuxMicrophonesAsync()
    {
        if (!HasLinuxMicrophonePicker || _readLinuxMicrophonePreference is not { } readPreference) return;
        EndLinuxMicrophoneRefresh();
        var request = new CancellationTokenSource();
        _linuxMicrophoneRefresh = request;
        // Do not hide an already presented choice during a repeated refresh.
        if (_linuxMicrophones.Status != LinuxMicrophoneInventoryStatus.Complete)
            _linuxMicrophones = LinuxMicrophoneInventory.Checking;
        _linuxMicrophoneFeedback = "";
        NotifyLinuxMicrophonePicker();
        try
        {
            _linuxMicrophoneReceipt = readPreference();
            NotifyLinuxMicrophonePicker();
            var result = await _readLinuxMicrophones(request.Token);
            if (!ReferenceEquals(_linuxMicrophoneRefresh, request) || request.IsCancellationRequested ||
                !ReferenceEquals(readPreference, _readLinuxMicrophonePreference)) return;
            _linuxMicrophoneReceipt = readPreference();
            _linuxMicrophones = result;
            NotifyLinuxMicrophonePicker();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (DbException) when (ReferenceEquals(_linuxMicrophoneRefresh, request))
        {
            _linuxMicrophones = LinuxMicrophoneInventory.Incomplete;
            _linuxMicrophoneFeedback = UiText.T("无法读取本机麦克风设置。");
            NotifyLinuxMicrophonePicker();
        }
        finally
        {
            if (ReferenceEquals(_linuxMicrophoneRefresh, request))
                _linuxMicrophoneRefresh = null;
            request.Dispose();
        }
    }

    internal void EndLinuxMicrophoneRefresh()
    {
        var prior = _linuxMicrophoneRefresh;
        _linuxMicrophoneRefresh = null;
        prior?.Cancel();
        if (_linuxMicrophones.Status == LinuxMicrophoneInventoryStatus.Checking)
        {
            _linuxMicrophones = LinuxMicrophoneInventory.Incomplete;
            NotifyLinuxMicrophonePicker();
        }
    }

    internal void ApplyLinuxMicrophone(LinuxMicrophoneOption option)
    {
        if (!HasLinuxMicrophonePicker || _writeLinuxMicrophonePreference is not { } write ||
            !LinuxMicrophoneProjection.IsEnabled ||
            !LinuxMicrophoneProjection.Options.Any(row => ReferenceEquals(row, option))) return;

        var previous = LinuxMicrophonePreferences.Decode(_linuxMicrophoneReceipt);
        if (option.Id == previous.Device?.Id &&
            (option.Id is not null || previous.CanUseSystemDefault)) return;

        var desired = option.Id is { } id
            ? LinuxMicrophonePreferences.EncodeDevice(new(id, option.Label))
            : LinuxMicrophonePreferences.EncodeSystemDefault();
        if (desired is null) return;
        try
        {
            var receipt = write(_linuxMicrophoneReceipt, desired);
            _linuxMicrophoneReceipt = receipt ?? _readLinuxMicrophonePreference?.Invoke();
            _linuxMicrophoneFeedback = receipt is null
                ? UiText.T("麦克风设置已变化，请重新选择。")
                : UiText.T("本机麦克风设置已保存。");
        }
        catch (DbException)
        {
            _linuxMicrophoneFeedback = UiText.T("无法保存本机麦克风设置。");
        }
        NotifyLinuxMicrophonePicker();
    }

    private void NotifyLinuxMicrophonePicker()
    {
        _linuxMicrophoneProjection = null;
        OnPropertyChanged(nameof(LinuxMicrophoneOptions));
        OnPropertyChanged(nameof(SelectedLinuxMicrophone));
        OnPropertyChanged(nameof(IsLinuxMicrophonePickerEnabled));
        OnPropertyChanged(nameof(LinuxMicrophoneFeedback));
    }
}
