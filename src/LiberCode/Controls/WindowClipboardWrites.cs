using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

internal static class WindowClipboardWrites
{
    private static readonly ConditionalWeakTable<TopLevel, ClipboardWriteObserver> Owners = new();

    public static ClipboardWriteObserver For(TopLevel owner) => Owners.GetValue(owner, static _ => new());

    public static Task<bool> TryCopyTextAsync(TopLevel owner, IClipboard clipboard, string text) =>
        For(owner).TryCopyTextAsync(text, async value => await clipboard.SetTextAsync(value));
}
