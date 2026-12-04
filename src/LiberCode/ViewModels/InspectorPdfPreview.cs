using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Contracts;
using LiberCode.Core.Preview;
using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record InspectorPdfScope(ProjectOption Project, string ContextId, string Checkout, InlineFileReference Selected);
    private sealed record InspectorPdfSelection(InspectorPdfScope Scope, LocalPdfPreviewOffer Offer, int Request);
    private InspectorPdfSelection? _inspectorPdfReview;
    private bool _openingInspectorPdf;

    [ObservableProperty]
    private string _inspectorPdfFeedback = "";

    public bool IsInspectorPdfSelected => !IsStaticPreview && ActiveInspectorFile is { } active &&
        LocalPdfPreviewSource.IsPdfCandidate(active.FullPath);

    public bool CanOpenInspectorPdf => _inspectorPdfReview is not null && !_openingInspectorPdf;

    private void ResetInspectorPdf()
    {
        _inspectorPdfReview = null;
        InspectorPdfFeedback = "";
        OnPropertyChanged(nameof(IsInspectorPdfSelected));
        OnPropertyChanged(nameof(CanOpenInspectorPdf));
    }

    private InspectorPdfScope? CaptureInspectorPdfScope(InlineFileReference file)
    {
        if (IsStaticPreview || IsImportedPreview ||
            CurrentProject is not { IsRemote: false, IsArchived: false, Location.Length: > 0 } project ||
            ComposerContextId is not { } context || ActiveThread is { } thread &&
                (_archivedThreads.Contains(thread.ThreadId) || _delegations.FindByChild(thread.ThreadId) is not null))
            return null;
        var directory = InspectorWorkingDirectory;
        return Path.IsPathFullyQualified(directory) &&
            !directory.StartsWith("//", StringComparison.Ordinal) && !directory.StartsWith(@"\\", StringComparison.Ordinal) &&
            Directory.Exists(directory)
            ? new(project, context, Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), file) : null;
    }

    private async Task LoadInspectorPdfAsync(InspectorPdfScope? scope, int request)
    {
        LocalPdfPreviewResult inspected;
        try
        {
            if (scope is null || scope.Selected.FullPath.StartsWith("//", StringComparison.Ordinal) ||
                scope.Selected.FullPath.StartsWith(@"\\", StringComparison.Ordinal) ||
                scope.Selected.FullPath.Contains("://", StringComparison.Ordinal) ||
                scope.Selected.FullPath.Any(char.IsControl))
                inspected = new(LocalPdfPreviewStatus.Disallowed);
            else
            {
                var path = Path.GetFullPath(scope.Selected.FullPath, scope.Checkout);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                inspected = await LocalPdfPreviewSource.InspectAsync(path, scope.Checkout, timeout.Token);
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or OperationCanceledException or NotSupportedException)
        {
            inspected = new(LocalPdfPreviewStatus.Unreadable);
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (request != _fileRequest || !IsInspectorPdfSelected || ActiveInspectorFile is not { } active ||
                CaptureInspectorPdfScope(active) != scope) return;
            if (inspected.Offer is { } offer && scope is not null)
                _inspectorPdfReview = new(scope, offer, request);
            InspectorPdfFeedback = PdfFeedback(inspected.Status);
            OnPropertyChanged(nameof(CanOpenInspectorPdf));
        });
    }

    internal async Task OpenInspectorPdfAsync(Func<bool> viewIsCurrent,
        Func<string, Func<bool>, CancellationToken, Task<bool>> platformOpen)
    {
        if (_openingInspectorPdf || _inspectorPdfReview is not { } reviewed || !viewIsCurrent()) return;
        bool IsCurrent() => viewIsCurrent() && IsFilesTab && _fileRequest == reviewed.Request &&
            ActiveInspectorFile is { } current && CaptureInspectorPdfScope(current) == reviewed.Scope &&
            ReferenceEquals(_inspectorPdfReview, reviewed);

        _openingInspectorPdf = true;
        OnPropertyChanged(nameof(CanOpenInspectorPdf));
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var result = await LocalPdfPreviewSource.RequestOpenAsync(reviewed.Offer, reviewed.Scope.Checkout, IsCurrent,
                (path, token) => platformOpen(path, IsCurrent, token), timeout.Token);
            if (_fileRequest != reviewed.Request || !viewIsCurrent()) return;
            if (result == LocalPdfPreviewStatus.Changed) _inspectorPdfReview = null;
            if (result is not LocalPdfPreviewStatus.Opened) InspectorPdfFeedback = PdfFeedback(result);
        }
        catch (OperationCanceledException)
        {
            if (_fileRequest == reviewed.Request && viewIsCurrent())
                InspectorPdfFeedback = PdfFeedback(LocalPdfPreviewStatus.OpenFailed);
        }
        finally
        {
            _openingInspectorPdf = false;
            OnPropertyChanged(nameof(CanOpenInspectorPdf));
        }
    }

    private static string PdfFeedback(LocalPdfPreviewStatus status) => UiText.T(status switch
    {
        LocalPdfPreviewStatus.Recognized => "已识别 PDF。LiberCode 不解析或内嵌渲染此文件。",
        LocalPdfPreviewStatus.Disallowed => "仅可打开当前本机工作区中的普通 PDF 文件。",
        LocalPdfPreviewStatus.Missing => "找不到此 PDF 文件。",
        LocalPdfPreviewStatus.TooLarge => "PDF 文件超过 16 MiB，无法预览或打开。",
        LocalPdfPreviewStatus.Unsupported => "文件没有有效的 PDF 标记，未打开。",
        LocalPdfPreviewStatus.OpenFailed => "无法使用系统阅读器打开 PDF。",
        LocalPdfPreviewStatus.Changed => "PDF 或工作区已更改，请重新选择文件。",
        _ => "无法读取此 PDF 文件。"
    });
}
