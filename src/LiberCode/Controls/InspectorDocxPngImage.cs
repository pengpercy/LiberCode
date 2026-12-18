using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Preview;

namespace LiberCode.Controls;

/// <summary>Owns one already-admitted embedded image only while its DOCX row is visible.</summary>
public sealed class InspectorDocxPngImage : Image
{
    public static readonly StyledProperty<DocxEmbeddedPngPreview?> PreviewProperty =
        AvaloniaProperty.Register<InspectorDocxPngImage, DocxEmbeddedPngPreview?>(nameof(Preview));

    public static readonly DirectProperty<InspectorDocxPngImage, bool> IsDecodeUnavailableProperty =
        AvaloniaProperty.RegisterDirect<InspectorDocxPngImage, bool>(nameof(IsDecodeUnavailable),
            image => image.IsDecodeUnavailable);

    private DocxEmbeddedPngPreview? _attempt;
    private Bitmap? _bitmap;
    private bool _mounted;
    private bool _decoding;
    private bool _decodeUnavailable;
    private bool _visibilityRefreshQueued;
    private Visual[] _visibilityAncestors = [];
    private long _revision;

    public bool IsDecodeUnavailable => _decodeUnavailable;

    public DocxEmbeddedPngPreview? Preview
    {
        get => GetValue(PreviewProperty);
        set => SetValue(PreviewProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PreviewProperty) Refresh();
        else if (change.Property == IsVisibleProperty) QueueVisibilityRefresh();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _mounted = true;
        _visibilityAncestors = this.GetVisualAncestors().ToArray();
        foreach (var ancestor in _visibilityAncestors) ancestor.PropertyChanged += AncestorVisibilityChanged;
        QueueVisibilityRefresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _mounted = false;
        foreach (var ancestor in _visibilityAncestors) ancestor.PropertyChanged -= AncestorVisibilityChanged;
        _visibilityAncestors = [];
        Refresh();
        base.OnDetachedFromVisualTree(e);
    }

    private void AncestorVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == IsVisibleProperty) QueueVisibilityRefresh();
    }

    private void QueueVisibilityRefresh()
    {
        if (!_mounted || _visibilityRefreshQueued) return;
        _visibilityRefreshQueued = true;
        // The effective visibility propagates after an ancestor's property change.
        Dispatcher.UIThread.Post(() =>
        {
            _visibilityRefreshQueued = false;
            Refresh();
        }, DispatcherPriority.Loaded);
    }

    private void Refresh()
    {
        var requested = _mounted && IsEffectivelyVisible ? Preview : null;
        if (!ReferenceEquals(requested, _attempt))
        {
            _attempt = null;
            _revision++;
            SetAndRaise(IsDecodeUnavailableProperty, ref _decodeUnavailable, false);
            Source = null;
            if (_bitmap is { } previous)
            {
                _bitmap = null;
                Dispatcher.UIThread.Post(previous.Dispose, DispatcherPriority.Background);
            }
        }
        if (requested is null || ReferenceEquals(requested, _attempt) || _decoding) return;
        _attempt = requested;
        _decoding = true;
        _ = DecodeAsync(requested, _revision);
    }

    private async Task DecodeAsync(DocxEmbeddedPngPreview requested, long revision)
    {
        Bitmap? pending = null;
        try
        {
            pending = await Task.Run(() =>
            {
                using var stream = new MemoryStream(requested.Bytes.ToArray(), writable: false);
                var bitmap = new Bitmap(stream);
                if (bitmap.PixelSize.Width == requested.Width && bitmap.PixelSize.Height == requested.Height)
                    return bitmap;
                bitmap.Dispose();
                return null;
            });
            if (!OwnsDecode(requested, revision)) return;
            if (pending is null)
            {
                SetAndRaise(IsDecodeUnavailableProperty, ref _decodeUnavailable, true);
                return;
            }
            _bitmap = pending;
            Source = pending;
            pending = null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A decoder refusal is scoped to this one image; the rendered document remains available.
            if (OwnsDecode(requested, revision))
                SetAndRaise(IsDecodeUnavailableProperty, ref _decodeUnavailable, true);
        }
        finally
        {
            pending?.Dispose();
            _decoding = false;
            Refresh();
        }
    }

    private bool OwnsDecode(DocxEmbeddedPngPreview requested, long revision) =>
        _mounted && IsEffectivelyVisible && revision == _revision && ReferenceEquals(Preview, requested);
}
