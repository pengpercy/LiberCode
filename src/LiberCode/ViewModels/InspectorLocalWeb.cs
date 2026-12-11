using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed record InspectorLocalPortRow(string Terminal, string Address, LocalPreviewPort Proof);

public sealed partial class MainWindowViewModel
{
    private CancellationTokenSource? _localPreviewWork;
    private CancellationTokenSource? _localDiscoveryWork;

    [ObservableProperty]
    private IReadOnlyList<InspectorLocalPortRow> _localPreviewPorts = [];

    [ObservableProperty]
    private string _localPreviewFeedback = "";

    [ObservableProperty]
    private string _localPreviewText = "";

    [ObservableProperty]
    private Bitmap? _localPreviewImage;

    [ObservableProperty]
    private bool _localPreviewBusy;

    public bool HasLocalWebControls => !IsStaticPreview && !IsImportedPreview && LocalPreviewPortsSupported;

    private bool LocalPreviewPortsSupported =>
        LiberCode.Core.Preview.LocalPreviewPorts.IsSupported &&
        CurrentProject is { IsRemote: false, IsArchived: false } && Path.IsPathFullyQualified(InspectorWorkingDirectory);

    private bool OwnsLocalWebSurface(string checkout) => !IsStaticPreview && !IsImportedPreview && IsRightPanelOpen && IsPreviewTab &&
        LocalPreviewPortsSupported && ProjectWorkspace.PathComparer.Equals(InspectorWorkingDirectory, checkout);

    [RelayCommand]
    private async Task DiscoverLocalPreviewPorts()
    {
        SyncPreviewProject();
        var checkout = InspectorWorkingDirectory;
        if (!OwnsLocalWebSurface(checkout)) return;
        ClearLiveLocalWeb(clearChoices: true);
        using var owned = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _localDiscoveryWork = owned;
        owned.CancelAfter(TimeSpan.FromSeconds(3));
        LocalPreviewBusy = true;
        var terminals = Terminals.Where(tab => tab.RemoteHost is null && tab.LifecycleRoute is null &&
            ProjectWorkspace.PathComparer.Equals(tab.WorkingDirectory, checkout)).Take(8).ToArray();
        try
        {
            var rows = await Task.Run(() => ProjectLocalPreviewChoices(terminals.SelectMany(tab => tab.PinLocalPreviewOwner() is { } owner
                    ? LiberCode.Core.Preview.LocalPreviewPorts.Discover(owner, checkout, owned.Token)
                        .Select(proof => new InspectorLocalPortRow(tab.Title, proof.Url, proof)) : [])), owned.Token);
            if (!ReferenceEquals(_localDiscoveryWork, owned) || owned.IsCancellationRequested || !OwnsLocalWebSurface(checkout)) return;
            LocalPreviewPorts = rows;
            LocalPreviewFeedback = UiText.T(rows.Length > 0
                ? "选择本机端口以加载静态预览。"
                : "当前终端未发现可验证的本机回环端口。");
        }
        catch (OperationCanceledException) when (owned.IsCancellationRequested)
        {
            if (!_hostLifetime.IsCancellationRequested && ReferenceEquals(_localDiscoveryWork, owned) && OwnsLocalWebSurface(checkout))
                LocalPreviewFeedback = UiText.T("本机预览已超时。");
        }
        finally
        {
            if (ReferenceEquals(_localDiscoveryWork, owned))
            {
                _localDiscoveryWork = null;
                LocalPreviewBusy = false;
            }
        }
    }

    [RelayCommand]
    private async Task OpenLocalPreviewPort(InspectorLocalPortRow? row)
    {
        if (row is null || !LocalPreviewPorts.Any(item => ReferenceEquals(item, row))) return;
        PreviewAddress = row.Address;
        RefreshPreview();
        await LoadOwnedWebPreviewAsync(row);
    }

    [RelayCommand]
    private async Task LoadTypedLocalPreview()
    {
        RefreshPreview();
        await LoadOwnedWebPreviewAsync(null);
    }

    private async Task LoadOwnedWebPreviewAsync(InspectorLocalPortRow? requested)
    {
        var checkout = InspectorWorkingDirectory;
        if (!OwnsLocalWebSurface(checkout)) return;
        ClearLiveLocalWeb(clearChoices: false);
        if (_previewAddressSession.Error != PreviewAddressError.None) return;
        if (!Uri.TryCreate(_previewAddressSession.ValidatedReadAddress, UriKind.Absolute, out var address))
        {
            LocalPreviewFeedback = UiText.T("此地址没有可验证的终端端口。请先查找本机端口。");
            return;
        }
        var matches = LocalPreviewPorts.Where(row => row.Proof.Matches(address)).Take(2).ToArray();
        var row = requested is not null && matches.Contains(requested) ? requested : matches.Length == 1 ? matches[0] : null;
        if (row is null)
        {
            LocalPreviewFeedback = UiText.T("此地址没有可验证的终端端口。请先查找本机端口。");
            return;
        }

        var owner = CancellationTokenSource.CreateLinkedTokenSource(_hostLifetime.Token);
        _localPreviewWork = owner;
        LocalPreviewBusy = true;
        Bitmap? image = null;
        var observing = false;
        bool IsCurrent() => ReferenceEquals(_localPreviewWork, owner) && !owner.IsCancellationRequested &&
            OwnsLocalWebSurface(checkout) && _previewAddressSession.ValidatedReadAddress == address.AbsoluteUri;
        try
        {
            var (result, decoded) = await Task.Run(async () =>
            {
                var response = await LocalWebPreview.ReadAsync(address.AbsoluteUri, row.Proof, owner.Token);
                return (response, response.Raster is { } bytes ? DecodeInspectorRaster(bytes) : null);
            }, owner.Token);
            image = decoded;
            if (!IsCurrent()) return;

            if (result.Status == LocalWebPreviewStatus.Ready && result.Raster is not null && image is null)
                result = new(LocalWebPreviewStatus.InvalidContent);
            LocalPreviewFeedback = UiText.T(LocalWebFeedbackText(result.Status));
            if (result.Status != LocalWebPreviewStatus.Ready) return;
            LocalPreviewImage = image;
            image = null;
            LocalPreviewText = result.Text ?? "";
            LocalPreviewBusy = false;

            observing = true;
            _ = ObserveLocalListenerAsync(row, owner, IsCurrent);
        }
        catch (OperationCanceledException) when (owner.IsCancellationRequested) { }
        finally
        {
            image?.Dispose();
            if (!observing)
            {
                if (ReferenceEquals(_localPreviewWork, owner))
                {
                    _localPreviewWork = null;
                    LocalPreviewBusy = false;
                }
                owner.Dispose();
            }
        }
    }

    private async Task ObserveLocalListenerAsync(InspectorLocalPortRow row, CancellationTokenSource owner, Func<bool> isCurrent)
    {
        // Metadata only while this view is visible. Never poll HTTP or
        // keep showing a verified snapshot after the pinned listener dies/rebinds.
        try
        {
            while (isCurrent())
            {
                await Task.Delay(TimeSpan.FromSeconds(1), owner.Token);
                if (await Task.Run(() => LiberCode.Core.Preview.LocalPreviewPorts.IsCurrent(row.Proof, owner.Token), owner.Token))
                    continue;
                if (isCurrent())
                {
                    LocalPreviewPorts = LocalPreviewPorts.Where(item => !ReferenceEquals(item, row)).ToArray();
                    ClearLiveLocalWeb(clearChoices: false);
                    LocalPreviewFeedback = UiText.T(LocalWebFeedbackText(LocalWebPreviewStatus.Disconnected));
                }
                return;
            }
        }
        catch (OperationCanceledException) when (owner.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_localPreviewWork, owner))
            {
                _localPreviewWork = null;
                LocalPreviewBusy = false;
            }
            owner.Dispose();
        }
    }

    private void ClearLiveLocalWeb(bool clearChoices)
    {
        if (_localPreviewWork is { } pending)
        {
            _localPreviewWork = null;
            pending.Cancel();
        }
        if (clearChoices)
        {
            if (_localDiscoveryWork is { } discovery)
            {
                _localDiscoveryWork = null;
                discovery.Cancel();
            }
            LocalPreviewPorts = [];
        }
        if (LocalPreviewImage is { } image)
        {
            LocalPreviewImage = null;
            Dispatcher.UIThread.Post(image.Dispose, DispatcherPriority.Background);
        }
        LocalPreviewText = "";
        LocalPreviewFeedback = "";
        LocalPreviewBusy = false;
    }

    private static string LocalWebFeedbackText(LocalWebPreviewStatus status) => status switch
    {
        LocalWebPreviewStatus.Ready => "静态预览：未执行脚本，也未加载其他资源。",
        LocalWebPreviewStatus.Disconnected => "原本机服务已退出或端口已变化。请重新查找。",
        LocalWebPreviewStatus.RedirectBlocked => "已阻止重定向，未打开其他地址。",
        LocalWebPreviewStatus.UnsupportedMedia => "此本机响应不是受支持的网页、文本或图像。",
        LocalWebPreviewStatus.TooLarge => "本机响应超过安全预览大小。",
        LocalWebPreviewStatus.InvalidContent => "本机响应内容损坏或无法解码。",
        LocalWebPreviewStatus.Timeout => "本机预览已超时。",
        _ => "无法读取此本机预览。"
    };
    private static InspectorLocalPortRow[] ProjectLocalPreviewChoices(IEnumerable<InspectorLocalPortRow> rows) =>
        rows.DistinctBy(row => row.Address).OrderBy(row => row.Proof.Port).Take(32).ToArray();
}
