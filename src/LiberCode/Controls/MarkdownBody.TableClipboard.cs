using Avalonia.Input;
using Avalonia.Input.Platform;
using LiberCode.Core.Orchestration;
using LiberCode.Views;

namespace LiberCode.Controls;

public partial class MarkdownBody
{
    internal static async Task WriteHtmlTableClipboardAsync(IClipboard clipboard, string html, string plain)
    {
        try
        {
            var item = new DataTransferItem();
            item.SetText(plain);
            item.Set(Composer.ContextHtmlFormat, OperatingSystem.IsWindows() ? MarkdownTableHtml.EncodeWindowsClipboard(html) : html);
            var transfer = new DataTransfer();
            transfer.Add(item);
            await clipboard.SetDataAsync(transfer);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException or IOException)
        {
            await clipboard.SetTextAsync(plain);
        }
    }
}
