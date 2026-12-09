using System.Data.Common;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private static string ExchangeText(string zh, string en) => UiText.IsEnglish ? en : zh;

    private void AddDraftExchangeItems(ContextMenu menu)
    {
        var export = new MenuItem { Name = "ExportDraftPackage", IsEnabled = false };
        var import = new MenuItem { Name = "ImportDraftPackage", IsEnabled = false };
        export.Click += (_, _) => ExchangeDraft(false);
        import.Click += (_, _) => ExchangeDraft(true);
        menu.Items.Add(export);
        menu.Items.Add(import);
        menu.Opened += (_, _) =>
        {
            export.Header = ExchangeText("导出草稿文件…", "Export draft file…");
            import.Header = ExchangeText("导入草稿文件…", "Import draft file…");
            var vm = DataContext as MainWindowViewModel;
            export.IsEnabled = CanInsertCodeFence() && vm?.GetDraftExchangeOwner(false) is not null;
            import.IsEnabled = CanInsertCodeFence() && vm?.GetDraftExchangeOwner(true) is not null;
        };
    }

    private async void ExchangeDraft(bool importing)
    {
        if (!CanInsertCodeFence() || DataContext is not MainWindowViewModel vm ||
            TopLevel.GetTopLevel(this) is not Window window || vm.DraftExchangeFiles is not { } cache ||
            vm.GetDraftExchangeOwner(importing) is not { } owner || vm.BeginComposerImport() is not { } operation) return;
        var storage = window.StorageProvider;
        var token = operation.Token;
        try
        {
            if (importing && storage.CanOpen)
            {
                var type = new FilePickerFileType("LiberCode draft") { Patterns = ["*.lcdraft"] };
                var chosen = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = ExchangeText("选取草稿文件", "Choose draft file"), FileTypeFilter = [type], AllowMultiple = false
                });
                using var selected = chosen.FirstOrDefault();
                if (selected is null) return;
                if (selected.TryGetLocalPath() is not { } path || !await ComposerDraftExchange.IsRegularLocalPackageAsync(path, token))
                    throw new InvalidDataException("draft-local-file");
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(DataContext, vm) || vm.GetDraftExchangeOwner(true, operation) != owner) return;
                vm.ShowAttachmentPreparation(operation);
                var package = await Task.Run(async () =>
                {
                    await using var stream = File.OpenRead(path);
                    var result = await ComposerDraftExchange.ReadAsync(stream, owner.Project, owner.Thread, cache, token);
                    foreach (var file in result.Attachments.DistinctBy(file => file.Hash))
                    {
                        if (!await cache.VerifyAsync(file, token)) throw new InvalidDataException("draft-object-unavailable");
                        if (file.MimeType == "application/octet-stream") continue;
                        await using var data = File.OpenRead(cache.PathFor(file));
                        var probe = await ComposerAttachment.ReadAsync(file.Name, data, token);
                        try { if (probe.MimeType != file.MimeType) throw new InvalidDataException("draft-mime"); }
                        finally { probe.Preview?.Dispose(); probe.DiscardTemporaryImport(); }
                    }
                    return result;
                }, token);
                if (!ReferenceEquals(DataContext, vm) || vm.GetDraftExchangeOwner(true, operation) != owner ||
                    !await ConfirmDraftPackageAsync(window, package)) return;
                foreach (var file in package.Attachments.DistinctBy(file => file.Hash))
                    if (!await cache.VerifyAsync(file, token)) throw new InvalidDataException("draft-object-unavailable");
                if (!ReferenceEquals(DataContext, vm) || !vm.ApplyDraftExchange(owner, operation, package))
                    throw new InvalidDataException("draft-conflict");
                vm.AttachmentFeedback = ExchangeText("已填入草稿，未发送。", "Draft imported. Nothing was sent.");
            }
            else if (!importing && storage.CanPickFolder)
            {
                var choices = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = ExchangeText("选择草稿文件的保存目录", "Choose a folder to save the draft file"), AllowMultiple = false
                });
                using var selected = choices.FirstOrDefault();
                if (selected is null) return;
                if (selected.TryGetLocalPath() is not { } folder || !Directory.Exists(folder) ||
                    File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("draft-local-folder");
                if (vm.CaptureDraftExchange(owner, operation) is not { } package || !ReferenceEquals(DataContext, vm)) return;
                vm.ShowAttachmentPreparation(operation);
                var name = $"libercode-{Guid.NewGuid():N}.lcdraft";
                var temporary = Path.Combine(folder, "." + name + ".tmp");
                var created = false;
                try
                {
                    var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
                    if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    await using (var stream = new FileStream(temporary, options))
                    {
                        created = true;
                        await Task.Run(() => ComposerDraftExchange.WriteAsync(stream, package, cache, token), token);
                        await stream.FlushAsync(token);
                    }
                    token.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(DataContext, vm) || vm.CaptureDraftExchange(owner, operation) is not { } current ||
                        current.Body != package.Body || !current.Attachments.SequenceEqual(package.Attachments)) return;
                    File.Move(temporary, Path.Combine(folder, name), overwrite: false);
                    created = false;
                    vm.AttachmentFeedback = ExchangeText($"草稿文件已保存：{name}", $"Draft file saved: {name}");
                }
                finally
                {
                    if (created)
                        try { File.Delete(temporary); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or DbException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            if (ReferenceEquals(DataContext, vm) && vm.ComposerContextId == owner.Thread)
                vm.AttachmentFeedback = ExchangeText("草稿文件无法处理。可能内容不完整、会话不匹配，或已有草稿；未覆盖原草稿。",
                    "Could not transfer the draft. It may be incomplete, belong to another conversation, or conflict with an existing draft. Nothing was overwritten.");
        }
        finally { vm.EndComposerImport(operation); }
    }

    internal static Task<bool> ConfirmDraftPackageAsync(Window owner, ComposerDraftExchangePackage package)
    {
        var apply = new Button { Name = "ConfirmDraftImport", Content = ExchangeText("填入草稿", "Fill draft") };
        var cancel = new Button { Name = "CancelDraftImport", Content = ExchangeText("取消", "Cancel") };
        var dialog = new Window
        {
            Title = ExchangeText("核对草稿文件", "Review draft file"), Width = 520, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(18), Spacing = 8, Children = {
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text = ExchangeText("只填入当前空白草稿，不会发送。", "This fills the empty draft without sending it.") },
                new TextBox { Text = package.Body, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 140, AcceptsReturn = true },
                new TextBox { Text = string.Join("\n", package.Attachments.Select(item => item.Name)), IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap, MaxHeight = 100, AcceptsReturn = true, IsVisible = package.Attachments.Length > 0 },
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { cancel, apply } }
            } }
        };
        cancel.Click += (_, _) => dialog.Close(false);
        apply.Click += (_, _) => dialog.Close(true);
        return dialog.ShowDialog<bool>(owner);
    }
}
