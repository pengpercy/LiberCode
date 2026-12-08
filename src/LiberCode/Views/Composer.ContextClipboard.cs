using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    internal static readonly DataFormat<string> ContextFragmentFormat =
        DataFormat.CreateStringApplicationFormat("libercode-composer-context");
    internal static readonly DataFormat<string> ContextHtmlFormat = DataFormat.CreateStringPlatformFormat(
        OperatingSystem.IsMacOS() ? "public.html" : OperatingSystem.IsWindows() ? "HTML Format" : "text/html");
    private CapturedContext? _capturedContext;
    private sealed record CapturedContext(long Visit, int Start, string Text, ComposerContextClipboard.Fragment Fragment);

    private async Task<ComposerContextClipboard.Fragment?> ReadClipboardContextAsync(IAsyncDataTransfer data, string text)
    {
        if (text.Length is 0 or > 64_000) return null;
        ComposerContextClipboard.Fragment? decoded = null;
        try
        {
            if (data.Formats.Contains(ContextFragmentFormat))
                decoded = ComposerContextClipboard.Decode(await data.TryGetValueAsync(ContextFragmentFormat));
            if (decoded?.SingleLiteral != text && data.Formats.Contains(ContextHtmlFormat))
                decoded = ComposerContextClipboard.DecodeHtml(await data.TryGetValueAsync(ContextHtmlFormat));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException)
        {
            // Unsupported platform formats cannot interfere with a normal plain-text paste.
            return null;
        }
        return decoded?.SingleLiteral == text ? decoded : null;
    }

    private async void CopyComposerContext(object? sender, RoutedEventArgs args)
    {
        if (args.Handled || _capturedContext is not { } captured || captured.Visit != _draftUndoScopeRevision ||
            Math.Min(MessageInput.SelectionStart, MessageInput.SelectionEnd) != captured.Start ||
            MessageInput.SelectedText != captured.Text || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        args.Handled = true;
        try
        {
            var item = new DataTransferItem();
            item.SetText(captured.Text);
            item.Set(ContextFragmentFormat, captured.Fragment.Json);
            // Windows CF_HTML has its own byte-offset header. Do not emit an invalid native format there.
            if (!OperatingSystem.IsWindows()) item.Set(ContextHtmlFormat,
                ComposerContextClipboard.EncodeHtml(captured.Text, captured.Fragment));
            var transfer = new DataTransfer();
            transfer.Add(item);
            await clipboard.SetDataAsync(transfer);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException)
        {
            try { await clipboard.SetTextAsync(captured.Text); }
            catch (Exception fallback) when (fallback is ArgumentException or InvalidOperationException or NotSupportedException or IOException) { }
        }
    }
}
