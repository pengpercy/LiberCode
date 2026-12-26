using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Preview;
using LiberCode.Contracts;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.Controls;

// Reservation includes in-flight canonicalization, decoder scratch and the
// mounted native bitmap. It is never released merely because a visit changes.
internal sealed class ChatLiteralPngSlot : StackPanel
{
    private sealed class Lease : IDisposable
    {
        private static int _reserved;
        private int _released;
        private const int Limit = 8;
        internal static Lease? TryAcquire()
        {
            while (true)
            {
                var count = Volatile.Read(ref _reserved);
                if (count >= Limit) return null;
                if (Interlocked.CompareExchange(ref _reserved, count + 1, count) == count) return new();
            }
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) Interlocked.Decrement(ref _reserved);
        }
    }

    private readonly string _literal, _caption, _fallback;
    private readonly ChatTurnViewModel _owner;
    private readonly Func<bool> _owns;
    private readonly ChatTurnRecord _record;
    private readonly Action _recordReplaced;
    private readonly Image _image = new()
    {
        Stretch = Stretch.Uniform, MaxWidth = 420, MaxHeight = 350,
        IsHitTestVisible = false, Focusable = false, IsVisible = false
    };
    private readonly TextBlock _label = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private Visual[] _ancestors = [];
    private MainWindowViewModel? _workspace;
    private MessagesTimeline? _timeline;
    private CancellationTokenSource? _pending;
    private Bitmap? _bitmap;
    private Lease? _bitmapLease;
    private bool _mounted, _attempted, _retired, _queued;
    private long _revision;

    internal ChatLiteralPngSlot(string literal, string caption, string fallback,
        ChatTurnViewModel owner, Func<bool> owns, Action recordReplaced)
    {
        (_literal, _caption, _fallback, _owner, _owns, _recordReplaced) = (literal, caption, fallback, owner, owns, recordReplaced);
        _record = owner.Record;
        IsHitTestVisible = false;
        Focusable = false;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        Spacing = 4;
        _image.Classes.Add("chatLiteralDataPng");
        AutomationProperties.SetName(_image, caption);
        _label.Text = fallback;
        _label.Classes.Add("muted");
        Children.Add(_image);
        Children.Add(_label);
    }

    internal void Retire()
    {
        _retired = true;
        Refresh();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
    {
        base.OnAttachedToVisualTree(args);
        _mounted = true;
        _owner.PropertyChanged += OwnerChanged;
        _timeline = this.FindAncestorOfType<MessagesTimeline>();
        if (_timeline is not null) _timeline.DataContextChanged += TimelineChanged;
        _workspace = _timeline?.DataContext as MainWindowViewModel;
        if (_workspace is not null) _workspace.PropertyChanged += WorkspaceChanged;
        _ancestors = this.GetVisualAncestors().ToArray();
        foreach (var ancestor in _ancestors) ancestor.PropertyChanged += VisibilityChanged;
        QueueRefresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
    {
        _mounted = false;
        _owner.PropertyChanged -= OwnerChanged;
        if (_workspace is not null) _workspace.PropertyChanged -= WorkspaceChanged;
        _workspace = null;
        if (_timeline is not null) _timeline.DataContextChanged -= TimelineChanged;
        _timeline = null;
        foreach (var ancestor in _ancestors) ancestor.PropertyChanged -= VisibilityChanged;
        _ancestors = [];
        Refresh();
        base.OnDetachedFromVisualTree(args);
    }

    private void OwnerChanged(object? sender, PropertyChangedEventArgs args) => Refresh();
    private void WorkspaceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.IsViewingNativeAgent) or nameof(MainWindowViewModel.IsAssistantProgressHostOpen))
            Refresh();
    }
    private void TimelineChanged(object? sender, EventArgs args) => Refresh();
    private void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == IsVisibleProperty) QueueRefresh();
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs args)
    {
        base.OnPropertyChanged(args);
        if (args.Property == IsVisibleProperty) QueueRefresh();
        if (args.Property == DataContextProperty) Refresh();
    }
    private void QueueRefresh()
    {
        if (!_mounted || _queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(() => { _queued = false; Refresh(); }, DispatcherPriority.Loaded);
    }
    private bool Wanted() => _mounted && !_retired && IsEffectivelyVisible &&
        _workspace is { IsAssistantProgressHostOpen: true, IsImportedPreview: false } &&
        ReferenceEquals(_timeline?.DataContext, _workspace) && ReferenceEquals(_owner.Record, _record) && _owns();

    private void Refresh()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Send);
            return;
        }
        // Exact record reference is a generation, even when a refresh keeps
        // identical Markdown. Never let an older generation publish pixels.
        if (_mounted && !_retired && !ReferenceEquals(_owner.Record, _record))
        {
            _recordReplaced();
            if (!_retired) _retired = true;
        }
        if (!Wanted())
        {
            _attempted = false;
            _revision++;
            _pending?.Cancel();
            _image.Source = null;
            _image.IsVisible = false;
            _label.Text = _fallback;
            if (_bitmap is { } previous)
            {
                var reservation = _bitmapLease!;
                _bitmap = null;
                _bitmapLease = null;
                Dispatcher.UIThread.Post(() =>
                {
                    try { previous.Dispose(); }
                    finally { reservation.Dispose(); }
                }, DispatcherPriority.Background);
            }
            return;
        }
        if (_attempted || _pending is not null || _bitmap is not null) return;
        _attempted = true;
        if (Lease.TryAcquire() is not { } lease) return;
        var cancellation = new CancellationTokenSource();
        _pending = cancellation;
        _ = DecodeAsync(cancellation, lease, _revision);
    }

    private async Task DecodeAsync(CancellationTokenSource cancellation, Lease lease, long revision)
    {
        Bitmap? pending = null;
        var transferred = false;
        try
        {
            pending = await Task.Run(() =>
            {
                var token = cancellation.Token;
                var admitted = ChatLiteralDataPng.Prepare(_literal, token);
                if (admitted is null) return null;
                token.ThrowIfCancellationRequested();
                using var stream = new MemoryStream(admitted.Bytes.ToArray(), writable: false);
                var bitmap = new Bitmap(stream);
                if (bitmap.PixelSize.Width == admitted.Width && bitmap.PixelSize.Height == admitted.Height) return bitmap;
                bitmap.Dispose();
                return null;
            });
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (pending is null || cancellation.IsCancellationRequested || revision != _revision ||
                    !ReferenceEquals(_pending, cancellation) || !Wanted()) return;
                _bitmap = pending;
                _bitmapLease = lease;
                transferred = true;
                pending = null;
                _image.Source = _bitmap;
                _image.IsVisible = true;
                _label.Text = _caption;
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                try { pending?.Dispose(); }
                finally
                {
                    if (!transferred) lease.Dispose();
                    if (ReferenceEquals(_pending, cancellation)) _pending = null;
                    cancellation.Dispose();
                    Refresh();
                }
            });
        }
    }
}
