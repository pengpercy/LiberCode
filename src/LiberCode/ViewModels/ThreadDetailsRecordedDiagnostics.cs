using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const string RecordedDetailsSetting = "threadDetails.recordedDiagnostics.v1";
    private enum DetailsVisibility { Default, Show, Hide }
    private readonly record struct RecordedDetailsPreferences(bool SharedDefault,
        DetailsVisibility Usage, DetailsVisibility Context)
    {
        public bool ShowUsage => Usage == DetailsVisibility.Default ? SharedDefault : Usage == DetailsVisibility.Show;
        public bool ShowContext => Context == DetailsVisibility.Default ? SharedDefault : Context == DetailsVisibility.Show;
    }

    private RecordedDetailsPreferences _recordedDetailsPreferences;
    [ObservableProperty] private string _recordedThreadDetailsError = "";

    public bool CanConfigureRecordedThreadDetails => PersistentEngine is not null && OwnsRecordedDetailsThread;
    public bool DefaultRecordedThreadDetailsVisible => _recordedDetailsPreferences.SharedDefault;
    public bool ThreadDetailsUsageIsDefault => _recordedDetailsPreferences.Usage == DetailsVisibility.Default;
    public bool ThreadDetailsUsageIsShown => _recordedDetailsPreferences.Usage == DetailsVisibility.Show;
    public bool ThreadDetailsUsageIsHidden => _recordedDetailsPreferences.Usage == DetailsVisibility.Hide;
    public bool ThreadDetailsContextIsDefault => _recordedDetailsPreferences.Context == DetailsVisibility.Default;
    public bool ThreadDetailsContextIsShown => _recordedDetailsPreferences.Context == DetailsVisibility.Show;
    public bool ThreadDetailsContextIsHidden => _recordedDetailsPreferences.Context == DetailsVisibility.Hide;
    public bool HasRecordedThreadUsage => RecordedThreadUsage.Length != 0;
    public bool HasRecordedThreadContext => RecordedThreadContext.Length != 0;

    private bool OwnsRecordedDetailsThread => !IsStaticPreview && !IsImportedPreview &&
        !IsOrchestrationClosing && CurrentProject is { IsRemote: false, IsArchived: false } project &&
        ActiveThread is { LocalSideChatParentId: null, ImportedConversation: null } thread && thread.ProjectId == project.Id &&
        !_archivedThreads.Contains(thread.ThreadId);

    private (long? Context, ProviderUsageLimit? Usage) CollectRecordedDetails()
    {
        if (!OwnsRecordedDetailsThread || ActiveThread is not { } thread ||
            Providers.Any(provider => provider.InstanceId == thread.Selection.InstanceId &&
                !string.IsNullOrEmpty(provider.Configuration?.RemoteHost))) return default;

        var context = ContextWindowTokens.LatestRecorded(thread);
        ProviderUsageLimit? usage = null;
        var turns = thread.Turns;
        var first = Math.Max(0, turns.Count - ContextWindowTokens.RecordedTurnLimit);
        // Limits are independent recorded failure receipts, not context
        // observations. Keep their existing newest-turn selection unchanged.
        for (var i = turns.Count - 1; i >= first && usage is null; i--)
        {
            if (turns[i] is not { IsInherited: false, Execution: { IsAgentWake: false } execution } ||
                execution.Selection.InstanceId != thread.Selection.InstanceId ||
                execution.Selection.Driver != thread.Selection.Driver) continue;
            if (execution is { Started: true, Status: ThreadStatus.Failed, UsageLimit: { } limit })
                usage = limit;
        }
        return (context, usage);
    }

    public string RecordedThreadContext =>
        _recordedDetailsPreferences.ShowContext && CollectRecordedDetails().Context is { } used
            ? string.Format(CultureInfo.CurrentCulture, UiText.T("上下文窗口：已记录 {0} 个令牌"), ContextWindowTokens.Format(used, UiText.UsageNumberCulture))
            : "";

    public string RecordedThreadUsage
    {
        get
        {
            if (!_recordedDetailsPreferences.ShowUsage || CollectRecordedDetails().Usage is not { } limit) return "";
            return limit.ResetAt is { } reset
                ? string.Format(CultureInfo.CurrentCulture, UiText.T("最近记录的限额 · 重置时间 {0}"),
                    reset.ToLocalTime().ToString("g", CultureInfo.CurrentCulture))
                : UiText.T("最近记录的限额 · 重置时间未知");
        }
    }

    private void InitializeRecordedDetailsPreferences()
    {
        try { _recordedDetailsPreferences = ParseRecordedDetails(PersistentEngine?.ReadSetting(RecordedDetailsSetting)) ?? default; }
        catch (DbException) { }
    }

    [RelayCommand]
    private void SetRecordedThreadDetailsVisibility(string? action)
    {
        if (!CanConfigureRecordedThreadDetails || PersistentEngine is not { } store) return;
        RecordedDetailsPreferences? committed = null;
        try
        {
            if (!store.TryTransformSetting(RecordedDetailsSetting, value =>
                {
                    if (ParseRecordedDetails(value) is not { } current) return null;
                    committed = action switch
                    {
                        "shared" => current with { SharedDefault = !current.SharedDefault },
                        "usage:default" => current with { Usage = DetailsVisibility.Default },
                        "usage:show" => current with { Usage = DetailsVisibility.Show },
                        "usage:hide" => current with { Usage = DetailsVisibility.Hide },
                        "context:default" => current with { Context = DetailsVisibility.Default },
                        "context:show" => current with { Context = DetailsVisibility.Show },
                        "context:hide" => current with { Context = DetailsVisibility.Hide },
                        "reset" => default(RecordedDetailsPreferences),
                        _ => null
                    };
                    if (committed is not { } next) return null;
                    var byDefault = next.SharedDefault ? "true" : "false";
                    return $$"""{"default":{{byDefault}},"usage":"{{VisibilityValue(next.Usage)}}","context":"{{VisibilityValue(next.Context)}}"}""";
                }, timeoutSeconds: 2) || committed is not { } prefs)
            {
                RecordedThreadDetailsError = UiText.T("未能保存会话详情显示设置。");
                return;
            }
            _recordedDetailsPreferences = prefs;
            RecordedThreadDetailsError = "";
            NotifyRecordedDetails();
        }
        catch (DbException)
        {
            RecordedThreadDetailsError = UiText.T("未能保存会话详情显示设置。");
        }
    }

    private void NotifyRecordedDetails()
    {
        OnPropertyChanged(nameof(CanConfigureRecordedThreadDetails));
        OnPropertyChanged(nameof(DefaultRecordedThreadDetailsVisible));
        OnPropertyChanged(nameof(ThreadDetailsUsageIsDefault));
        OnPropertyChanged(nameof(ThreadDetailsUsageIsShown));
        OnPropertyChanged(nameof(ThreadDetailsUsageIsHidden));
        OnPropertyChanged(nameof(ThreadDetailsContextIsDefault));
        OnPropertyChanged(nameof(ThreadDetailsContextIsShown));
        OnPropertyChanged(nameof(ThreadDetailsContextIsHidden));
        OnPropertyChanged(nameof(HasRecordedThreadUsage));
        OnPropertyChanged(nameof(HasRecordedThreadContext));
        OnPropertyChanged(nameof(RecordedThreadUsage));
        OnPropertyChanged(nameof(RecordedThreadContext));
    }

    private static RecordedDetailsPreferences? ParseRecordedDetails(string? value)
    {
        if (value is null) return default(RecordedDetailsPreferences);
        if (value.Length > 1024) return null;
        try
        {
            using var document = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            return new(root.TryGetProperty("default", out var shared) && shared.ValueKind == JsonValueKind.True,
                ReadVisibility(root, "usage"), ReadVisibility(root, "context"));
        }
        catch (JsonException) { return null; }
    }

    private static DetailsVisibility ReadVisibility(JsonElement row, string key) =>
        row.TryGetProperty(key, out var state) && state.ValueKind == JsonValueKind.String
            ? state.GetString() switch
            {
                "show" => DetailsVisibility.Show,
                "hide" => DetailsVisibility.Hide,
                _ => DetailsVisibility.Default
            } : DetailsVisibility.Default;

    private static string VisibilityValue(DetailsVisibility value) => value switch
    {
        DetailsVisibility.Show => "show",
        DetailsVisibility.Hide => "hide",
        _ => "default"
    };
}
