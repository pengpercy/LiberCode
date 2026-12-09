using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Helpers;

/// <summary>
/// For URLs already delivered by this application's platform lifetime only.
/// Does not register schemes, forward from another process, load a web page or persist links.
/// </summary>
public sealed class DesktopWebLinkActivation : IDisposable
{
    private const int PendingLimit = 32;
    private readonly Queue<Uri> _pending = new();
    private readonly Action<string> _reportDiagnostic;
    private TaskCompletionSource? _idle;
    private bool _processing;
    private IActivatableLifetime? _platform;
    private Window? _owner;
    private Window? _review;
    private bool _ready;
    private bool _disposed;

    public DesktopWebLinkActivation() : this(code => AppDiagnostics.Event(code)) { }

    internal DesktopWebLinkActivation(Action<string> reportDiagnostic) => _reportDiagnostic = reportDiagnostic;

    /// <summary>Observes the current busy period, including arrivals before it becomes idle.</summary>
    public Task DrainAsync()
    {
        Dispatcher.UIThread.VerifyAccess();
        return _idle?.Task ?? Task.CompletedTask;
    }

    public void Subscribe(Application application)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || _platform is not null) return;
        if (application.TryGetFeature<IActivatableLifetime>() is { } platform)
        {
            _platform = platform;
            platform.Activated += Activated;
        }
    }

    private void Activated(object? sender, ActivatedEventArgs args)
    {
        if (args is not ProtocolActivatedEventArgs protocol || args.Kind != ActivationKind.OpenUri) return;
        if (Dispatcher.UIThread.CheckAccess()) Receive(protocol.Uri);
        else Dispatcher.UIThread.Post(() => Receive(protocol.Uri));
    }

    public void Receive(Uri incoming)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || _pending.Count >= PendingLimit ||
            !ChatWebUrls.TryCreate(incoming.OriginalString, out var url) || !string.IsNullOrEmpty(url.UserInfo)) return;
        _idle ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending.Enqueue(url);
        ReviewNext();
    }

    public void Attach(Window window)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed || ReferenceEquals(window, _owner)) return;
        DetachOwner();
        _owner = window;
        window.Opened += OwnerOpened;
        window.Closed += OwnerClosed;
        if (window.IsVisible) OwnerOpened(window, EventArgs.Empty);
    }

    private void OwnerOpened(object? sender, EventArgs args)
    {
        _ready = true;
        // The native Opened callback may run while window creation is still
        // in progress. Do not synchronously start a modal during that callback.
        Dispatcher.UIThread.Post(ReviewNext, DispatcherPriority.Loaded);
    }

    private void OwnerClosed(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, _owner)) DetachOwner();
    }

    private void DetachOwner()
    {
        _ready = false;
        if (_owner is { } owner)
        {
            owner.Opened -= OwnerOpened;
            owner.Closed -= OwnerClosed;
            _owner = null;
        }
        if (_review is { IsVisible: true } review) review.Close();
    }

    private async void ReviewNext()
    {
        if (_disposed || !_ready || _processing || _pending.Count == 0 || _owner is not { IsVisible: true } owner) return;
        var url = _pending.Dequeue();
        _processing = true;
        try
        {
            var panel = BuildReview(url);
            _review = panel;
            if (owner.WindowState == WindowState.Minimized) owner.WindowState = WindowState.Normal;
            owner.Activate();
            var approved = await panel.ShowDialog<bool>(owner);
            if (approved && !_disposed && _ready && ReferenceEquals(owner, _owner) && owner.IsVisible)
                ChatBrowserLink.OpenApproved(owner, url, () => ReportIfOpen("desktop.web-link.launch-failed"));
        }
        catch (OperationCanceledException) { /* One cancelled review or handoff must not stop the inbox. */ }
        catch (InvalidOperationException) when (_disposed || !_ready || !ReferenceEquals(owner, _owner) || !owner.IsVisible)
        {
            // Closing the owner between activation and opening the modal is normal.
        }
        catch (Exception)
        {
            // Failure of one item cannot reach Avalonia's unhandled async-void
            // path or prevent later reviews. Never record the URL or exception text.
            ReportIfOpen("desktop.web-link.review-failed");
        }
        finally
        {
            _review = null;
            _processing = false;
            SettleIdle();
            if (!_disposed && _pending.Count > 0)
                Dispatcher.UIThread.Post(ReviewNext, DispatcherPriority.Loaded);
        }
    }

    private void ReportIfOpen(string code)
    {
        if (_disposed) return;
        try { _reportDiagnostic(code); }
        catch (Exception) { /* Reporting must not keep this inbox busy or stop later items. */ }
    }

    private void SettleIdle()
    {
        if (_processing || _pending.Count != 0 || _idle is not { } idle) return;
        _idle = null;
        idle.TrySetResult();
    }

    private static Window BuildReview(Uri url)
    {
        var dialog = new Window
        {
            Name = "DesktopWebLinkReview",
            Title = UiText.T("打开网页链接"),
            Width = 520,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        var open = new Button { Name = "OpenReviewedWebLink", Content = UiText.T("在浏览器中打开") };
        var cancel = new Button { Name = "CancelReviewedWebLink", Content = UiText.T("取消") };
        open.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            dialog.Close(false);
        };
        var address = new TextBox
        {
            Name = "ReviewedWebLinkAddress", Text = url.AbsoluteUri, IsReadOnly = true,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxHeight = 150
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 12,
            Children =
            {
                new TextBlock { Text = UiText.T("打开网页链接"), FontWeight = Avalonia.Media.FontWeight.SemiBold },
                address,
                new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { cancel, open }
                }
            }
        };
        return dialog;
    }

    public void Dispose()
    {
        Dispatcher.UIThread.VerifyAccess();
        if (_disposed) return;
        _disposed = true;
        if (_platform is { } platform) platform.Activated -= Activated;
        _platform = null;
        _pending.Clear();
        DetachOwner();
        SettleIdle();
    }
}
