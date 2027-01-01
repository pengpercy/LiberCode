using System.Data.Common;
using System.Globalization;
using Avalonia.Threading;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class SettingsViewModel
{
    private const int DefaultAutoSettleDays = AutoSettlePolicy.SuggestedDays;
    private SqliteOrchestrationEngine? _autoSettlePolicyStore;
    private AutoSettlePolicy _confirmedAutoSettlePolicy;
    private string? _confirmedAutoSettleRaw;
    private bool _autoSettlePolicyReadable;
    private bool _editingAutoSettleDays;
    private string _autoSettleDaysDraft = DefaultAutoSettleDays.ToString(CultureInfo.InvariantCulture);
    private string _autoSettlePolicyFeedback = "";

    internal event Action? AutoSettlePolicyChanged;

    public bool CanConfigureAutoSettlePolicy => _autoSettlePolicyStore is not null && _autoSettlePolicyReadable;
    public bool CanEditAutoSettleDays => CanConfigureAutoSettlePolicy && _confirmedAutoSettlePolicy.Enabled;

    public string AutoSettlePolicyFeedback => UiText.T(_autoSettlePolicyFeedback);
    public bool HasAutoSettlePolicyFeedback => _autoSettlePolicyFeedback.Length != 0;

    public bool AutoSettlePolicyEnabled
    {
        get => CanConfigureAutoSettlePolicy && _confirmedAutoSettlePolicy.Enabled;
        set
        {
            // The explicit switch and the device-page reset are the only
            // entry points for enabling or disabling this automatic action.
            if (value == AutoSettlePolicyEnabled) return;
            if (CanConfigureAutoSettlePolicy && IsDeviceAutoSettlePage)
            {
                _editingAutoSettleDays = false;
                SaveAutoSettlePolicy(value ? DefaultAutoSettleDays : null);
            }
            // A rejected edit must restore the native toggle once its
            // current event has finished propagating through the binding.
            Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(AutoSettlePolicyEnabled)));
        }
    }

    public string AutoSettleDaysDraft
    {
        get => _autoSettleDaysDraft;
        set
        {
            // Text changes alone never touch persisted settings.
            if (_editingAutoSettleDays) SetProperty(ref _autoSettleDaysDraft, value ?? "");
        }
    }

    private bool IsDeviceAutoSettlePage => _scopedThreadPage is null && ReferenceEquals(SelectedPage, DeviceThreadsPage);

    internal void InitializeAutoSettlePolicy(SqliteOrchestrationEngine? store)
    {
        _autoSettlePolicyStore = store;
        _editingAutoSettleDays = false;
        RefreshAutoSettlePolicy();
    }

    internal void RefreshAutoSettlePolicy()
    {
        // An edit owns the exact raw setting that was read when focus
        // entered the field. A reactivation may refresh an idle editor, but
        // must never silently replace a dirty editor's compare-and-swap base.
        if (_editingAutoSettleDays) return;
        ReadAutoSettlePolicy("");
    }

    internal void BeginAutoSettleDaysEdit()
    {
        if (_editingAutoSettleDays || !IsDeviceAutoSettlePage) return;
        RefreshAutoSettlePolicy();
        _editingAutoSettleDays = CanEditAutoSettleDays;
    }

    internal void CommitAutoSettleDaysEdit(string? draft, bool finishEditing)
    {
        if (!_editingAutoSettleDays) return;
        // Leaving this exact device-scope editor retires its ownership.
        // Clearing the draft is safe; updating a different scope is not.
        _editingAutoSettleDays = false;
        if (!CanEditAutoSettleDays || !IsDeviceAutoSettlePage)
        {
            ReadAutoSettlePolicy("");
            return;
        }

        if (!AutoSettlePolicy.TryParseDays(draft, out var days))
            ReadAutoSettlePolicy("请输入 1–90 之间的整数天数。");
        else
            SaveAutoSettlePolicy(days);

        // Enter does not blur the text box. Subsequent edits can continue
        // using the newly confirmed snapshot; a later blur of the unchanged
        // canonical value must not create a second write or revision.
        _editingAutoSettleDays = !finishEditing && CanEditAutoSettleDays && IsDeviceAutoSettlePage;
    }

    internal void CancelAutoSettleDaysEdit(bool finishEditing = true)
    {
        if (!_editingAutoSettleDays) return;
        _editingAutoSettleDays = false;
        ReadAutoSettlePolicy("");
        _editingAutoSettleDays = !finishEditing && CanEditAutoSettleDays && IsDeviceAutoSettlePage;
    }

    private void SaveAutoSettlePolicy(int? days)
    {
        if (!CanConfigureAutoSettlePolicy || _autoSettlePolicyStore is not { } store)
        {
            ReadAutoSettlePolicy("");
            return;
        }
        if (_confirmedAutoSettlePolicy.Days == days)
        {
            // Repeated Enter and unchanged blur only refresh the observation.
            ReadAutoSettlePolicy("");
            return;
        }
        var feedback = "自动收尾设置未保存。请重新检查当前设置。";
        var accepted = false;
        try
        {
            if (AutoSettlePolicy.TryCreate(days, DateTimeOffset.UtcNow, _confirmedAutoSettlePolicy, out var next) &&
                next.Serialize() is { } nextRaw &&
                store.TryWriteAutoSettlePolicy(_confirmedAutoSettleRaw, nextRaw))
            {
                feedback = "";
                accepted = true;
            }
        }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException) { }

        // Even after success a peer can publish a new revision. Render the
        // current durable state, not a speculative enabled toggle.
        ReadAutoSettlePolicy(feedback);
        if (accepted) AutoSettlePolicyChanged?.Invoke();
    }

    private void ReadAutoSettlePolicy(string feedback)
    {
        string? raw = null;
        AutoSettlePolicy policy = default;
        var readable = false;
        if (_autoSettlePolicyStore is { } store)
        {
            try
            {
                raw = store.ReadSetting(AutoSettlePolicy.SettingKey);
                readable = AutoSettlePolicy.TryRead(raw, out policy);
            }
            catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException) { }
            // A malformed setting is neither an opt-in nor an invitation to
            // replace an unknown document with a new enabled policy.
            if (!readable)
                feedback = "无法读取自动收尾设置；暂时不可编辑。";
        }

        _confirmedAutoSettleRaw = raw;
        _confirmedAutoSettlePolicy = readable ? policy : default;
        _autoSettlePolicyReadable = readable;
        _autoSettleDaysDraft = (_confirmedAutoSettlePolicy.Days ?? DefaultAutoSettleDays).ToString(CultureInfo.InvariantCulture);
        _autoSettlePolicyFeedback = feedback;
        // This searchable row has a specialized editor, so its modification
        // receipt mirrors the confirmed device policy rather than draft text.
        FindDeviceRow(ThreadsPage, "自动收尾").Value = _confirmedAutoSettlePolicy.Enabled ? "enabled" : "";
        OnPropertyChanged(nameof(CanConfigureAutoSettlePolicy));
        OnPropertyChanged(nameof(CanEditAutoSettleDays));
        OnPropertyChanged(nameof(AutoSettlePolicyEnabled));
        OnPropertyChanged(nameof(AutoSettleDaysDraft));
        OnPropertyChanged(nameof(AutoSettlePolicyFeedback));
        OnPropertyChanged(nameof(HasAutoSettlePolicyFeedback));
    }
}
