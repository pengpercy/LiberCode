using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using LiberCode.Core.Sync;

namespace LiberCode.ViewModels;

public sealed partial class DevicePairingSettings
{
    [ObservableProperty] private bool _offlineExportApproved;
    [ObservableProperty] private bool _offlineExportBusy;
    [ObservableProperty] private string _offlineExportStatus = "";
    private Target? _offlineApprovalTarget;
    private string? _offlineApprovalExcerpt;
    private long _offlineExportRevision;

    partial void OnOfflineExportApprovedChanged(bool value)
    {
        _offlineApprovalTarget = value ? _review : null;
        _offlineApprovalExcerpt = value ? Excerpt : null;
        ++_offlineExportRevision;
    }

    private void ResetOfflineExport()
    {
        OfflineExportApproved = false;
        OfflineExportStatus = "";
        ++_offlineExportRevision;
    }

    internal async Task SaveOfflineExcerptAsync(Func<Task<string?>> choosePath, Func<bool> isViewCurrent)
    {
        if (OfflineExportBusy || _offlineApprovalTarget is not { } target || _offlineApprovalExcerpt is not { } excerpt ||
            !OfflineExportApproved) return;
        var revision = _offlineExportRevision;
        bool StillApproved() => isViewCurrent() && !_lifetime.IsCancellationRequested &&
            _offlineExportRevision == revision && OfflineExportApproved && _review == target &&
            _current?.Invoke()?.Scope == target.Scope && ReadRegistration(target.Scope) == target.Registration &&
            string.Equals(Excerpt, excerpt, StringComparison.Ordinal);
        if (!StillApproved())
        {
            ResetOfflineExport();
            OfflineExportStatus = UiText.T("未导出：会话或批准内容已变化。");
            return;
        }

        string? temporary = null;
        OfflineExportBusy = true;
        OfflineExportStatus = "";
        try
        {
            var html = ReadOnlyOfflinePage.RenderApprovedExcerpt(excerpt, UiText.IsEnglish);
            var selected = await choosePath();
            if (selected is null || !StillApproved()) return;
            if (!Path.IsPathFullyQualified(selected) || selected.StartsWith("//", StringComparison.Ordinal) ||
                selected.StartsWith(@"\\", StringComparison.Ordinal) ||
                !string.Equals(Path.GetExtension(selected), ".html", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Offline HTML export requires a local .html file.");

            var path = Path.GetFullPath(selected);
            var folder = Path.GetDirectoryName(path)!;
            if (!Directory.Exists(folder) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Export folder is not local.");
            var stagingPath = Path.Combine(folder, $".libercode-{Guid.NewGuid():N}.tmp");
            var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew, Options = FileOptions.Asynchronous };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var file = new FileStream(stagingPath, options))
            {
                temporary = stagingPath;
                await file.WriteAsync(Encoding.UTF8.GetBytes(html), _lifetime);
                await file.FlushAsync(_lifetime);
            }

            if (!StillApproved()) return;
            File.Move(stagingPath, path, overwrite: false);
            temporary = null;
            ResetOfflineExport();
            OfflineExportStatus = UiText.T("已保存离线 HTML。可用浏览器打开；此副本不会随共享撤销而删除。");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (StillApproved())
                OfflineExportStatus = UiText.T("无法保存离线快照。请为新的本机 HTML 文件选择一个未使用的文件名。");
        }
        finally
        {
            OfflineExportBusy = false;
            if (temporary is not null)
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
