using System.Globalization;
using LiberCode.Core.Persistence;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed record LocalTokenChartBar(LocalTokenPeriod Period, bool Hourly, double CodexHeight, double ClaudeHeight)
{
    public double TotalHeight => CodexHeight + ClaudeHeight;
    public string Label => Period.BucketStart.ToString(Hourly ? "MM-dd HH:mm" : "MM-dd", CultureInfo.InvariantCulture);
    public string Detail
    {
        get
        {
            var from = Period.From.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
            var through = Period.Through.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture);
            var range = $"[{from}, {through}{(Period.IncludeThrough ? "]" : ")")} UTC";
            if (Period.Records == 0) return range + " · " + UiText.T("无完整本机 Token 观测");
            return range + Environment.NewLine + string.Format(CultureInfo.CurrentCulture,
                UiText.T("已观测 Token 合计 {0:N0}；Codex {1:N0}（{2:N0} 条）；Claude {3:N0}（{4:N0} 条）"),
                Period.Total, Period.Codex, Period.CodexRecords, Period.Claude, Period.ClaudeRecords);
        }
    }
}

public sealed class LocalTokenModelChoice
{
    internal LocalTokenModelChoice(ProviderDriverKind? driver, string? modelId)
    {
        Driver = driver;
        ModelId = modelId;
    }
    public ProviderDriverKind? Driver { get; }
    public string? ModelId { get; }
    public string Label => Driver is null ? UiText.T("所有本机模型") : $"{Driver} · {ModelId}";
}


public sealed partial class SettingsViewModel
{
    private IReadOnlyList<LocalTokenChartBar> _localTokenChartBars = [];
    private LocalTokenChartBar? _localTokenChartSelection;
    private int? _chartNotificationOwner;
    public IReadOnlyList<LocalTokenChartBar> LocalTokenChartBars => _localTokenChartBars;
    public bool HasLocalTokenChart => _localTokenChartBars.Count != 0;
    public LocalTokenChartBar? LocalTokenChartSelection
    {
        get => _localTokenChartSelection;
        set
        {
            if (_chartNotificationOwner == _modelFilterGeneration) return;
            if (value is not null && !_localTokenChartBars.Any(bar => ReferenceEquals(bar, value))) return;
            SetProperty(ref _localTokenChartSelection, value);
        }
    }

    private IReadOnlyList<LocalTokenModelChoice> _localTokenModelChoices = [];
    private LocalTokenModelChoice? _localTokenModelChoice;
    private UsageSnapshot? _modelFilterSnapshot;
    private int _modelFilterGeneration;
    public IReadOnlyList<LocalTokenModelChoice> LocalTokenModelChoices => _localTokenModelChoices;
    public bool HasLocalTokenModels => _localTokenModelChoices.Count > 1;
    public LocalTokenModelChoice? LocalTokenModelChoiceSelection
    {
        get => _localTokenModelChoice;
        set
        {
            // Do not let synchronous ComboBox binding feedback select a newly
            // owned object at the old index before publishing the all reset.
            if (_chartNotificationOwner == _modelFilterGeneration) return;
            // Binding may transiently report null when replacing ItemsSource.
            // Only a choice owned by this exact snapshot may drive projection.
            if (value is null || ReferenceEquals(value, _localTokenModelChoice) ||
                !_localTokenModelChoices.Any(choice => ReferenceEquals(choice, value)) ||
                _modelFilterSnapshot is not { } snapshot || !OwnsModelSnapshot(snapshot, _localUsageVersion)) return;
            _localTokenModelChoice = value;
            ApplyModelProjection(snapshot, value, _localUsageVersion);
        }
    }

    private bool OwnsModelSnapshot(UsageSnapshot snapshot, int version) =>
        version == _localUsageVersion && !_localUsageViewClosed && SelectedPage?.Name == UsagePage &&
        ReferenceEquals(snapshot, _lastLocalUsage) && ReferenceEquals(snapshot, _modelFilterSnapshot);

    private void RetireModelFilter()
    {
        var operation = ++_modelFilterGeneration;
        _modelFilterSnapshot = null;
        _localTokenModelChoices = [];
        _localTokenModelChoice = null;
        AssignLocalTokenChart(null);
        NotifyModelProjection(operation, choicesChanged: true);
    }

    private LocalModelFilterRefresh? CaptureLocalModelFilterRefresh(object owner, string interval,
        Func<LocalUsageSummary> reader)
    {
        if (!OwnsLocalModelRateView(owner)) return null;
        if (_modelFilterSnapshot is { } snapshot && snapshot.Interval == interval &&
            OwnsModelSnapshot(snapshot, _localUsageVersion) &&
            _localTokenModelChoice is { Driver: { } driver, ModelId: { } id } choice &&
            _localTokenModelChoices.Any(item => ReferenceEquals(item, choice)))
            return new(owner, interval, reader, driver, id);

        // A second rate reload can supersede the first while the choices are
        // hidden. Carry only the same owner's exact identity in that case.
        return _modelFilterSnapshot is null && _retainedLocalModelFilter is { } pending &&
            ReferenceEquals(pending.Owner, owner) && pending.Interval == interval &&
            ReferenceEquals(pending.Reader, reader) ? pending : null;
    }

    private void PublishModelFilter(UsageSnapshot snapshot, int version, LocalModelFilterRefresh? retained)
    {
        if (version != _localUsageVersion || _localUsageViewClosed || SelectedPage?.Name != UsagePage ||
            !ReferenceEquals(snapshot, _lastLocalUsage)) return;
        _modelFilterSnapshot = snapshot;
        var all = new LocalTokenModelChoice(null, null);
        _localTokenModelChoices = snapshot.Summary.MeasuredTokens is { LimitExceeded: false, Models.Count: > 0 } measured
            ? new[] { all }.Concat(measured.Models.Select(model => new LocalTokenModelChoice(model.Driver, model.ModelId))).ToArray()
            : [];
        var restored = retained is not null && ReferenceEquals(retained, _retainedLocalModelFilter) &&
            OwnsLocalModelRateView(retained.Owner) && retained.Interval == snapshot.Interval &&
            ReferenceEquals(retained.Reader, snapshot.Interval == UsageSevenDays ? _localUsageReader : _localHourlyUsageReader)
            ? _localTokenModelChoices.SingleOrDefault(item => item.Driver == retained.Driver &&
                string.Equals(item.ModelId, retained.ModelId, StringComparison.Ordinal)) : null;
        _retainedLocalModelFilter = null;
        _localTokenModelChoice = restored ?? (_localTokenModelChoices.Count == 0 ? null : all);
        if (restored is not null)
        {
            ApplyModelProjection(snapshot, restored, version, choicesChanged: true);
            return;
        }
        // The refresh already owns the all-model informational rows.
        var operation = ++_modelFilterGeneration;
        AssignLocalTokenChart(snapshot.Summary.MeasuredTokens?.Chart);
        NotifyModelProjection(operation, choicesChanged: true);
    }

    private void ApplyModelProjection(UsageSnapshot snapshot, LocalTokenModelChoice choice, int version,
        bool choicesChanged = false)
    {
        var operation = ++_modelFilterGeneration;
        var summary = snapshot.Summary;
        var scoped = summary;
        if (choice.Driver is { } driver && choice.ModelId is { } id && summary.MeasuredTokens is { } measured)
        {
            bool Exact(ProviderDriverKind rowDriver, string rowId) => rowDriver == driver &&
                string.Equals(rowId, id, StringComparison.Ordinal);
            var rows = measured.Models.Where(row => Exact(row.Driver, row.ModelId)).ToArray();
            var chart = measured.Chart is null ? null : measured.ModelCharts.SingleOrDefault(row => Exact(row.Driver, row.ModelId))?.Chart;
            scoped = summary with
            {
                MeasuredTokens = measured with { Models = rows, Chart = chart },
                // Select already projected rows: do not reprice a globally
                // ambiguous literal model by removing another driver's row.
                ReferenceCosts = summary.ReferenceCosts is { } reference ? reference with
                {
                    Rows = reference.Rows.Where(row => Exact(row.Driver, row.ModelId)).ToArray()
                } : null
            };
        }
        bool Owns() => operation == _modelFilterGeneration && OwnsModelSnapshot(snapshot, version) &&
            ReferenceEquals(choice, _localTokenModelChoice);
        if (!Owns()) return;
        AssignLocalTokenChart(scoped.MeasuredTokens?.Chart);
        // Newly owned choice objects are not published until their matching
        // chart and help are ready. Ignore synchronous binding feedback alike.
        _chartNotificationOwner = operation;
        try
        {
            SetMeasuredTokenHelp(FindDeviceRow(UsagePage, RecordedTokens), scoped);
            if (!Owns()) return;
            SetReferenceCostHelp(FindDeviceRow(UsagePage, ReferenceCosts), scoped);
            if (!Owns()) return;
            NotifyModelProjection(operation, choicesChanged);
        }
        finally
        {
            if (_chartNotificationOwner == operation) _chartNotificationOwner = null;
        }
    }

    private void AssignLocalTokenChart(LocalTokenChart? chart)
    {
        var peak = chart?.Periods.Max(period => period.Total) ?? 0;
        double Scale(decimal count) => peak == 0 ? 0 : (double)(count / peak * 80m);
        _localTokenChartBars = chart is null ? [] :
            chart.Periods.Select(period => new LocalTokenChartBar(period, chart.Hourly,
                Scale(period.Codex), Scale(period.Claude))).ToArray();
        _localTokenChartSelection = _localTokenChartBars.LastOrDefault(bar => bar.Period.Records > 0);
    }

    private void NotifyModelProjection(int operation, bool choicesChanged)
    {
        _chartNotificationOwner = operation;
        try
        {
            // Set all backing values before any synchronous notification. Stop
            // publishing immediately if a subscriber retires or replaces the owner.
            if (choicesChanged)
            {
                OnPropertyChanged(nameof(LocalTokenModelChoices));
                if (operation != _modelFilterGeneration) return;
                OnPropertyChanged(nameof(HasLocalTokenModels));
                if (operation != _modelFilterGeneration) return;
            }
            OnPropertyChanged(nameof(LocalTokenModelChoiceSelection));
            if (operation != _modelFilterGeneration) return;
            OnPropertyChanged(nameof(LocalTokenChartBars));
            if (operation != _modelFilterGeneration) return;
            OnPropertyChanged(nameof(HasLocalTokenChart));
            if (operation != _modelFilterGeneration) return;
            OnPropertyChanged(nameof(LocalTokenChartSelection));
        }
        finally
        {
            if (_chartNotificationOwner == operation) _chartNotificationOwner = null;
        }
    }
}
