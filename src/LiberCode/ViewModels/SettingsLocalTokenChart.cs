using System.Globalization;
using LiberCode.Core.Persistence;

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

public sealed partial class SettingsViewModel
{
    private IReadOnlyList<LocalTokenChartBar> _localTokenChartBars = [];
    private LocalTokenChartBar? _localTokenChartSelection;
    public IReadOnlyList<LocalTokenChartBar> LocalTokenChartBars => _localTokenChartBars;
    public bool HasLocalTokenChart => _localTokenChartBars.Count != 0;
    public LocalTokenChartBar? LocalTokenChartSelection
    {
        get => _localTokenChartSelection;
        set
        {
            if (value is not null && !_localTokenChartBars.Any(bar => ReferenceEquals(bar, value))) return;
            SetProperty(ref _localTokenChartSelection, value);
        }
    }

    private void SetLocalTokenChart(LocalTokenChart? chart)
    {
        // This is called only by the same generation-checked local usage
        // publication; every cancellation immediately retires its old chart.
        LocalTokenChartSelection = null;
        var peak = chart?.Periods.Max(period => period.Total) ?? 0;
        double Scale(decimal count) => peak == 0 ? 0 : (double)(count / peak * 80m);
        _localTokenChartBars = chart is null ? [] :
            chart.Periods.Select(period => new LocalTokenChartBar(period, chart.Hourly,
                Scale(period.Codex), Scale(period.Claude))).ToArray();
        OnPropertyChanged(nameof(LocalTokenChartBars));
        OnPropertyChanged(nameof(HasLocalTokenChart));
        LocalTokenChartSelection = _localTokenChartBars.LastOrDefault(bar => bar.Period.Records > 0);
    }
}
