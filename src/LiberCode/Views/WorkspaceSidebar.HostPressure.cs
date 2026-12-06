using System.Diagnostics;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class WorkspaceSidebar
{
    internal sealed record StrainedHost(string Host, string Name, HostPressureKind Kind);
    private readonly Dictionary<string, (DateTimeOffset? Until, HostPressureKind Kind)> _hostPressureHidden = new(StringComparer.Ordinal);
    private StrainedHost[] _strainedHosts = [];
    private CancellationTokenSource? _hostPressureStop;
    private Flyout? _hostPressureFlyout;
    private bool _hostPressureAttached;

    private void InitializeHostPressure()
    {
        AttachedToVisualTree += (_, _) =>
        {
            _hostPressureAttached = true;
            RestartHostPressure();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _hostPressureAttached = false;
            StopHostPressure();
        };
        DataContextChanged += (_, _) =>
        {
            if (_hostPressureAttached) RestartHostPressure();
        };
    }

    private void StopHostPressure()
    {
        _hostPressureStop?.Cancel();
        _hostPressureStop = null;
        _hostPressureFlyout?.Hide();
        _strainedHosts = [];
        HostPressureButton.IsVisible = false;
    }

    private void RestartHostPressure()
    {
        StopHostPressure();
        if (Workspace is not { IsStaticPreview: false } workspace) return;
        var stop = _hostPressureStop = new CancellationTokenSource();
        _ = WatchHostPressureAsync(workspace, stop);
    }

    private async Task WatchHostPressureAsync(MainWindowViewModel workspace, CancellationTokenSource stop)
    {
        var token = stop.Token;
        var monitors = new Dictionary<string, HostPressureMonitor>(StringComparer.Ordinal);
        using var remoteSlots = new SemaphoreSlim(3);
        using var interval = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            do
            {
                var active = workspace.ActiveHostPressureTargets();
                var registered = workspace.Settings.ProviderDevices
                    .Where(device => device.Host.Length == 0 || active.Contains(device.Host) && ProviderSetup.IsValidSshHost(device.Host))
                    .GroupBy(device => device.Host, StringComparer.Ordinal).Where(group => group.Count() == 1)
                    .Select(group => group.Single()).ToArray();
                foreach (var host in monitors.Keys.Except(registered.Select(device => device.Host), StringComparer.Ordinal).ToArray())
                    monitors.Remove(host);
                var probes = registered.Select(device =>
                {
                    if (!monitors.TryGetValue(device.Host, out var monitor))
                        monitors.Add(device.Host, monitor = new HostPressureMonitor());
                    return (Device: device, Monitor: monitor);
                }).ToArray();
                var readings = await Task.WhenAll(probes.Select((probe, index) => Task.Run(async () =>
                {
                    var host = probe.Device.Host;
                    if (host.Length == 0)
                        return new StrainedHost(host, probe.Device.Label,
                            await probe.Monitor.SampleAsync(ProjectMachine.Local, token));
                    await Task.Delay(TimeSpan.FromMilliseconds(100 * Math.Min(index, 8)), token);
                    await remoteSlots.WaitAsync(token);
                    try
                    {
                        return new StrainedHost(host, probe.Device.Label,
                            await probe.Monitor.SampleAsync(ProviderSetup.ProjectMachineFor(host), token));
                    }
                    finally { remoteSlots.Release(); }
                }, token)));
                token.ThrowIfCancellationRequested();
                var current = workspace.Settings.ProviderDevices.GroupBy(device => device.Host, StringComparer.Ordinal)
                    .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().Label, StringComparer.Ordinal);
                active = workspace.ActiveHostPressureTargets();
                ShowHostPressure(readings.Where(reading => current.ContainsKey(reading.Host) && (reading.Host.Length == 0 || active.Contains(reading.Host)))
                    .Select(reading => reading with { Name = current[reading.Host] }).ToArray());
            } while (await interval.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                Trace.TraceWarning("Host pressure monitoring stopped ({0}).", error.GetType().Name);
                ShowHostPressure([]);
            }
        }
        finally
        {
            if (ReferenceEquals(_hostPressureStop, stop)) _hostPressureStop = null;
            stop.Dispose();
        }
    }

    internal void ShowHostPressure(StrainedHost[] readings)
    {
        _strainedHosts = readings.Where(reading => reading.Kind != HostPressureKind.None).ToArray();
        RenderHostPressure();
    }

    private StrainedHost[] VisibleHostPressure()
    {
        var now = DateTimeOffset.Now;
        foreach (var (host, hidden) in _hostPressureHidden.ToArray())
        {
            if (hidden.Until.HasValue ? hidden.Until <= now : !_strainedHosts.Any(reading =>
                    reading.Host == host && (reading.Kind & hidden.Kind) != HostPressureKind.None))
                _hostPressureHidden.Remove(host);
        }
        return _strainedHosts.Select(reading => _hostPressureHidden.TryGetValue(reading.Host, out var hidden)
                ? reading with { Kind = reading.Kind & ~hidden.Kind } : reading)
            .Where(reading => reading.Kind != HostPressureKind.None).ToArray();
    }

    private void RenderHostPressure()
    {
        var visible = VisibleHostPressure();
        HostPressureButton.IsVisible = visible.Length > 0;
        if (visible.Length == 0)
        {
            _hostPressureFlyout?.Hide();
            return;
        }
        var text = visible.Length == 1 ? DescribeHostPressure(visible[0]) : UiText.IsEnglish
            ? $"{visible.Length} machines need attention" : $"{visible.Length} 台设备需要注意";
        HostPressureLabel.Text = text;
        ToolTip.SetTip(HostPressureButton, text);
        AutomationProperties.SetName(HostPressureButton, text);
    }

    private static string DescribeHostPressure(StrainedHost host) =>
        host.Kind.HasFlag(HostPressureKind.Memory) ? (UiText.IsEnglish ? $"{host.Name} is low on memory" : $"{host.Name} 内存不足") :
        host.Kind.HasFlag(HostPressureKind.Disk) ? (UiText.IsEnglish ? $"{host.Name} is almost out of disk space" : $"{host.Name} 磁盘空间不足") :
        UiText.IsEnglish ? $"{host.Name} is overloaded" : $"{host.Name} 负载过高";

    private void OpenHostPressure(object? sender, RoutedEventArgs e)
    {
        var visible = VisibleHostPressure();
        if (visible.Length == 0) return;
        var content = new StackPanel { Spacing = 6 };
        foreach (var host in visible)
        {
            foreach (var kind in new[] { HostPressureKind.Memory, HostPressureKind.Disk })
                if (host.Kind.HasFlag(kind)) content.Children.Add(new TextBlock { Text = DescribeHostPressure(host with { Kind = kind }) });
            if ((host.Kind & (HostPressureKind.Cpu | HostPressureKind.Io)) != HostPressureKind.None)
                content.Children.Add(new TextBlock { Text = DescribeHostPressure(host with { Kind = HostPressureKind.Cpu }) });
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        content.Children.Add(actions);
        AddDismissButton("Until it clears", "直到恢复", () => null);
        AddDismissButton("For 1 hour", "1 小时", () => DateTimeOffset.Now.AddHours(1));
        AddDismissButton("Until tomorrow", "到明天", () => new DateTimeOffset(DateTime.Today.AddDays(1)));
        _hostPressureFlyout = new Flyout { Content = content, Placement = PlacementMode.TopEdgeAlignedLeft };
        _hostPressureFlyout.ShowAt(HostPressureButton);
        return;

        void AddDismissButton(string en, string zh, Func<DateTimeOffset?> until)
        {
            var button = new Button { Content = UiText.IsEnglish ? en : zh };
            button.Classes.Add("ghost");
            button.Click += (_, _) =>
            {
                var expiry = until();
                foreach (var host in visible)
                    _hostPressureHidden[host.Host] = (expiry, host.Kind | (_hostPressureHidden.TryGetValue(host.Host, out var prior) ? prior.Kind : HostPressureKind.None));
                _hostPressureFlyout?.Hide();
                RenderHostPressure();
            };
            actions.Children.Add(button);
        }
    }
}
