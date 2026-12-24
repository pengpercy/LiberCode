using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed record AccountUsageProviderChoice(string InstanceId, ProviderDriverKind Driver, string Display,
    ProviderConfiguration? Configuration, bool IsSupported);

public sealed record AccountUsageWindowRow(string Label, string Value, string Detail)
{
    public double? RemainingFraction { get; init; }
    public double? PaceTickFraction { get; init; }
    public string? RemainingAccessibleName { get; init; }
    public bool HasRemaining => RemainingFraction.HasValue;
    public bool HasPaceTick => PaceTickFraction.HasValue;
}

public sealed partial class SettingsViewModel
{
    private const string AccountUsageIdle = "请选择提供方实例，然后读取该账户的窗口。";
    private const string AccountUsageNoWorkspace = "此模式不读取提供方账户。";
    private CancellationTokenSource? _accountUsageRead;
    private int _accountUsageGeneration;
    private DispatcherTimer? _accountUsageExpiry;
    private Func<ProviderInstanceInfo, CancellationToken, Task<AccountUsageReading>>? _accountUsageFixture;

    [ObservableProperty] private IReadOnlyList<AccountUsageProviderChoice> _accountUsageProviders = [];
    [ObservableProperty] private AccountUsageProviderChoice? _selectedAccountUsageProvider;
    [ObservableProperty] private IReadOnlyList<AccountUsageWindowRow> _accountUsageRows = [];
    [ObservableProperty] private string _accountUsageStatus = "";
    [ObservableProperty] private bool _accountUsageBusy;
    public bool CanReadAccountUsage => _localUsageReader is not null && SelectedPage?.Name == UsagePage &&
        SelectedAccountUsageProvider is { IsSupported: true } && !AccountUsageBusy;

    internal void BindAccountUsageFixture(Func<ProviderInstanceInfo, CancellationToken, Task<AccountUsageReading>> reader) =>
        _accountUsageFixture = reader;

    internal void RefreshAccountUsageProviders()
    {
        var list = _allProviders.Select(item => item.Instance).Select(provider =>
            new AccountUsageProviderChoice(provider.InstanceId, provider.Driver,
                provider.DisplayName + " · " +
                (provider.Configuration?.RemoteHost is { Length: > 0 } host ? host : UiText.T("此设备")) + " · " + provider.InstanceId,
                provider.Configuration, ProviderSetup.SupportsAccountUsage(provider))).ToArray();
        if (!AccountUsageProviders.SequenceEqual(list))
        {
            var previous = SelectedAccountUsageProvider;
            AccountUsageProviders = list;
            SelectedAccountUsageProvider = previous is null ? null : list.FirstOrDefault(item => item == previous);
        }
        if (AccountUsageStatus.Length == 0) ResetAccountUsage();
    }

    partial void OnSelectedAccountUsageProviderChanged(AccountUsageProviderChoice? value) => ResetAccountUsage();
    partial void OnAccountUsageBusyChanged(bool value) => OnPropertyChanged(nameof(CanReadAccountUsage));

    internal void ResetAccountUsage()
    {
        _accountUsageGeneration++;
        _accountUsageRead?.Cancel();
        _accountUsageRead = null;
        _accountUsageExpiry?.Stop();
        AccountUsageRows = [];
        AccountUsageBusy = false;
        AccountUsageStatus = UiText.T(_localUsageReader is null ? AccountUsageNoWorkspace : SelectedAccountUsageProvider switch
        {
            { IsSupported: false } => "暂不支持读取此实例的账户窗口。",
            _ => AccountUsageIdle
        });
        OnPropertyChanged(nameof(CanReadAccountUsage));
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RefreshAccountUsageAsync()
    {
        if (!CanReadAccountUsage || SelectedAccountUsageProvider is not { } choice ||
            _allProviders.FirstOrDefault(row => row.Instance.InstanceId == choice.InstanceId && row.Instance.Driver == choice.Driver &&
                row.Instance.Configuration == choice.Configuration) is not { Instance: { } captured })
            return;

        ResetAccountUsage();
        var generation = _accountUsageGeneration;
        using var cancellation = new CancellationTokenSource();
        _accountUsageRead = cancellation;
        var ct = cancellation.Token;
        var reader = _accountUsageFixture ?? _providerSetup.ReadAccountUsageAsync;
        AccountUsageBusy = true;
        AccountUsageStatus = UiText.T("正在读取所选账户的用量窗口…");
        try
        {
            var result = await Task.Run(() => reader(captured, ct), ct);
            if (!IsCurrent()) return;
            if (result is { Status: AccountUsageReadStatus.Ready, ObservedAt: { } at, Windows: { } windows })
            {
                AccountUsageRows = windows.Select(window => FormatAccountWindow(window, at)).ToArray();
                AccountUsageStatus = TimelineWorkText.Format("账户 {0} · 读取于 {1:g}。不是实时余额。",
                    result.AccountLabel ?? UiText.T("未提供"), at.ToLocalTime());
                _accountUsageExpiry?.Stop();
                _accountUsageExpiry = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
                _accountUsageExpiry.Tick += (_, _) =>
                {
                    if (!IsCurrent()) return;
                    ResetAccountUsage();
                    AccountUsageStatus = UiText.T("上次读取已过期。请重新读取。");
                };
                _accountUsageExpiry.Start();
            }
            else
                AccountUsageStatus = AccountUsageError(result.Status);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            if (IsCurrent()) AccountUsageStatus = UiText.T("无法读取所选账户的用量。请重试。");
        }
        finally
        {
            if (ReferenceEquals(_accountUsageRead, cancellation))
            {
                _accountUsageRead = null;
                AccountUsageBusy = false;
            }
        }

        bool IsCurrent() => generation == _accountUsageGeneration && !ct.IsCancellationRequested &&
            SelectedPage?.Name == UsagePage && SelectedAccountUsageProvider == choice;
    }

    internal static string AccountUsageError(AccountUsageReadStatus status) => UiText.T(status switch
    {
        AccountUsageReadStatus.UnsupportedRoute => "暂不支持读取此实例的账户窗口。",
        AccountUsageReadStatus.ExecutableUnavailable => "未找到 Codex CLI。请检查所选实例的配置。",
        AccountUsageReadStatus.IdentityUnavailable => "无法确认该实例的 ChatGPT 登录。未显示用量。",
        AccountUsageReadStatus.IdentityChanged => "读取期间账户或登录状态已变化。请重新读取。",
        AccountUsageReadStatus.SnapshotUnavailable => "提供方未返回可验证的 Codex 用量窗口。",
        _ => "无法读取所选账户的用量。请重试。"
    });

    internal static AccountUsageWindowRow FormatAccountWindow(AccountUsageWindow window, DateTimeOffset at)
    {
        var individual = window.Kind == AccountUsageWindowKind.Individual;
        var label = UiText.T(window.Kind switch
        {
            AccountUsageWindowKind.Primary => "主用量窗口",
            AccountUsageWindowKind.Secondary => "次用量窗口",
            _ => "个人限额窗口"
        });
        var value = window.Percent is { } percent
            ? string.Format(UiText.UsageNumberCulture, UiText.T(individual ? "剩余 {0:0.##}%" : "已用 {0:0.##}%"), percent)
            : UiText.T("未提供用量");
        var duration = window.DurationMinutes is { } minutes
            ? TimelineWorkText.Format("窗口长度：{0:N0} 分钟", minutes) : UiText.T("未提供窗口长度");
        var reset = window.ResetAt is { } time && time > at
            ? TimelineWorkText.Format("重置：{0:g}（本机时间）", time.ToLocalTime()) : UiText.T("未提供可验证的重置时间");
        var elapsed = AccountWindowElapsedFraction(window, at);
        var pace = FormatUsageWindowPace(window, elapsed);
        decimal? remaining = window.Percent is >= 0 and <= 100
            ? individual ? window.Percent.Value : 100m - window.Percent.Value
            : null;
        return new(label, value, pace is null ? duration + " · " + reset : duration + " · " + pace + " · " + reset)
        {
            RemainingFraction = (double?)(remaining / 100m),
            PaceTickFraction = elapsed is { } fraction
                ? (double)Math.Clamp(RoundedWindowTimeRemaining(fraction) / 100m, .02m, .98m)
                : null,
            RemainingAccessibleName = remaining is { } reported
                ? string.Format(UiText.UsageNumberCulture, UiText.T("剩余 {0:0.##}%"), reported)
                : null
        };
    }

    // This describes the explicitly refreshed snapshot; it does not predict a
    // provider response or make automatic routing/recovery decisions.
    private static decimal? AccountWindowElapsedFraction(AccountUsageWindow window, DateTimeOffset at)
    {
        if (window.DurationMinutes is not > 0 || window.ResetAt is not { } reset || reset <= at ||
            window.Percent is not (>= 0 and <= 100))
            return null;
        var duration = (decimal)window.DurationMinutes.Value * TimeSpan.TicksPerMinute;
        return Math.Clamp(1m - (reset - at).Ticks / duration, 0m, 1m);
    }

    private static decimal RoundedWindowTimeRemaining(decimal elapsed) =>
        Math.Round((1m - elapsed) * 100m, MidpointRounding.AwayFromZero);

    private static string? FormatUsageWindowPace(AccountUsageWindow window, decimal? elapsedFraction)
    {
        if (elapsedFraction is not { } elapsed || window.Percent is not { } percent) return null;
        var used = window.Kind == AccountUsageWindowKind.Individual ? 100m - percent : percent;
        var gap = used - elapsed * 100m;
        var pace = UiText.T(gap > 5m ? "用量快于时间进度" : gap < -5m ? "用量慢于时间进度" : "用量接近时间进度");
        var remaining = RoundedWindowTimeRemaining(elapsed);
        return TimelineWorkText.Format("刷新时剩余 {0:0}% 窗口时间（{1}）", remaining, pace);
    }
}
