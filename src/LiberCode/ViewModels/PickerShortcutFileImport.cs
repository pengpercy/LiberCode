using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed record PickerShortcutFileChange(string Heading, string Before, string After);

public sealed partial class SettingsViewModel
{
    private PickerShortcutImportPlan? _pickerImportPreview;
    private PickerShortcutImportPlan? _pickerImportUndo;
    private CancellationTokenSource? _pickerImportRead;
    private string _pickerImportStatus = "";

    public bool HasPickerShortcutFileStore => _pickerShortcutStore is not null;
    public bool PickerShortcutFileBusy => _pickerImportRead is not null;
    public bool HasPickerShortcutFilePreview => _pickerImportPreview is not null;
    public bool CanUndoPickerShortcutFileImport => _pickerImportUndo is not null && !PickerShortcutFileBusy && !HasPickerShortcutFilePreview;
    public string PickerShortcutFileStatus => UiText.T(_pickerImportStatus);
    public IReadOnlyList<PickerShortcutFileChange> PickerShortcutFileChanges => _pickerImportPreview?.Changes.Select(change =>
        new PickerShortcutFileChange(UiText.T(PickerShortcutLabels[change.Command]),
            change.Before is null or "" ? ModelPickerShortcuts.Defaults.First(row => row.Command == change.Command).Default
                : FormatPickerImportBinding(change.Before),
            FormatPickerImportBinding(change.After))).ToArray() ?? [];

    private static string FormatPickerImportBinding(string raw) => raw == "off" ? UiText.T("停用") : raw;

    internal async Task PreviewPickerShortcutFileAsync(Func<CancellationToken, Task<Stream?>> open)
    {
        if (_pickerShortcutStore is not { } store || SelectedPage?.IsKeybindingsSection != true || PickerShortcutFileBusy) return;
        using var read = new CancellationTokenSource();
        _pickerImportRead = read;
        _pickerImportPreview = null;
        _pickerImportStatus = "";
        RefreshPickerShortcutFileProperties();
        try
        {
            await using var input = await open(read.Token);
            if (input is null || read.IsCancellationRequested) return;
            var result = await store.PreviewPickerShortcutImportAsync(input, OperatingSystem.IsMacOS(), read.Token);
            if (read.IsCancellationRequested || _pickerImportRead != read || SelectedPage?.IsKeybindingsSection != true) return;
            _pickerImportPreview = result.Plan;
            _pickerImportStatus = PickerImportStatusLabel(result.Status);
        }
        catch (OperationCanceledException)
        {
            if (!read.IsCancellationRequested) _pickerImportStatus = "无法读取快捷键文件。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (!read.IsCancellationRequested) _pickerImportStatus = "无法读取快捷键文件。";
        }
        finally
        {
            if (_pickerImportRead == read)
            {
                _pickerImportRead = null;
                RefreshPickerShortcutFileProperties();
            }
        }
    }

    [RelayCommand]
    private void ApplyPickerShortcutFile()
    {
        if (_pickerShortcutStore is not { } store || _pickerImportPreview is not { } plan ||
            SelectedPage?.IsKeybindingsSection != true || PickerShortcutFileBusy) return;
        _pickerImportPreview = null;
        var status = store.ApplyPickerShortcutImport(plan);
        if (status == PickerShortcutImportStatus.Applied) _pickerImportUndo = plan;
        SetPickerImportResult(status);
    }

    [RelayCommand]
    private void UndoPickerShortcutFile()
    {
        if (_pickerShortcutStore is not { } store || _pickerImportUndo is not { } plan ||
            SelectedPage?.IsKeybindingsSection != true || !CanUndoPickerShortcutFileImport) return;
        _pickerImportUndo = null;
        SetPickerImportResult(store.UndoPickerShortcutImport(plan));
    }

    [RelayCommand]
    internal void CancelPickerShortcutFilePreview()
    {
        _pickerImportRead?.Cancel();
        _pickerImportRead = null;
        _pickerImportPreview = null;
        _pickerImportStatus = "";
        RefreshPickerShortcutFileProperties();
    }

    private void SetPickerImportResult(PickerShortcutImportStatus status)
    {
        _pickerImportStatus = PickerImportStatusLabel(status);
        if (status is PickerShortcutImportStatus.Applied or PickerShortcutImportStatus.Undone or PickerShortcutImportStatus.BaselineChanged)
        {
            try
            {
                ReloadPickerShortcuts();
                PickerShortcutsChanged?.Invoke();
            }
            catch (DbException) { _pickerImportStatus = "无法刷新快捷键，请重新打开应用。"; }
        }
        RefreshPickerShortcutFileProperties();
    }

    private void RefreshPickerShortcutFileProperties()
    {
        OnPropertyChanged(nameof(PickerShortcutFileBusy));
        OnPropertyChanged(nameof(HasPickerShortcutFilePreview));
        OnPropertyChanged(nameof(CanUndoPickerShortcutFileImport));
        OnPropertyChanged(nameof(PickerShortcutFileStatus));
        OnPropertyChanged(nameof(PickerShortcutFileChanges));
    }

    private static string PickerImportStatusLabel(PickerShortcutImportStatus status) => status switch
    {
        PickerShortcutImportStatus.Ready => "检查下列变更。确认前不会修改快捷键。",
        PickerShortcutImportStatus.NoChanges => "此文件不会更改当前快捷键。",
        PickerShortcutImportStatus.TooLarge => "文件超过 8 KB 或规则数量超出限制。",
        PickerShortcutImportStatus.InvalidJson => "快捷键文件不是有效的 UTF-8 JSON。",
        PickerShortcutImportStatus.UnsupportedRule => "快捷键文件中的规则不受支持。只接受 command 和 key。",
        PickerShortcutImportStatus.UnknownAction => "文件包含未知的模型选择器动作。",
        PickerShortcutImportStatus.DuplicateAction => "文件包含重复的模型选择器动作。",
        PickerShortcutImportStatus.InvalidBinding => "文件包含无效的快捷键。",
        PickerShortcutImportStatus.ReservedBinding => "文件使用了应用保留的快捷键。",
        PickerShortcutImportStatus.Conflict => "文件中的快捷键与有效绑定冲突。",
        PickerShortcutImportStatus.Applied => "已导入模型选择器快捷键。",
        PickerShortcutImportStatus.Undone => "已撤销快捷键导入。",
        PickerShortcutImportStatus.BaselineChanged => "快捷键已在其它位置更改，本次操作未保存。",
        _ => "无法保存快捷键配置。"
    };
}
