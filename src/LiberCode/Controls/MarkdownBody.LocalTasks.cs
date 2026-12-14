using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using static LiberCode.Core.Orchestration.TranscriptMarkdown;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    private sealed record TaskSlot(CheckBox Box, string Label, string? Key,
        EventHandler<RoutedEventArgs> Click, Func<bool> HasCapture);
    private Dictionary<int, TaskSlot>? _taskSlots;
    internal bool ApplyingLocalTask { get; private set; }

    private void BindLocalTask(CheckBox box, Func<int, bool, bool> edit, int row, bool state, string line,
        NativeListItem item, int next)
    {
        void Apply(object? sender, RoutedEventArgs args)
        {
            if (sender is not CheckBox target) return;
            ApplyingLocalTask = true;
            try
            {
                if (!target.IsAttachedToVisualTree() || !target.IsEffectivelyVisible || !target.IsEffectivelyEnabled ||
                    target.IsChecked is not { } value || !edit(row, value)) target.IsChecked = state;
            }
            finally { ApplyingLocalTask = false; }
        }

        // Only the check character may change within a reusable source line.
        var marker = line.IndexOf('[');
        var key = next == row + 1 && item.Blocks is [{ FenceLanguage: null }] && marker >= 0 && marker + 2 < line.Length
            ? line.Remove(marker + 1, 1) : null;
        box.Click += Apply;
        (_taskSlots ??= [])[row] = new(box, item.Blocks[0].Text, key, Apply, TrackPointer(box));
    }

    // Pointer capture may outlast the pressed visual (e.g. moving outside).
    private static Func<bool> TrackPointer(CheckBox box)
    {
        IPointer? held = null;
        box.AddHandler(InputElement.PointerPressedEvent, (_, press) => held = press.Pointer,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        box.PointerCaptureLost += (_, _) => held = null;
        return () => ReferenceEquals(held?.Captured, box);
    }

    // A fresh preview owns the latest row mappings, callback, Find surface and
    // image lifetime. Transfer only unambiguous controls, never an old edit.
    internal void AdoptUnchangedTasks(MarkdownBody previous)
    {
        if (_taskSlots is not { } current || previous._taskSlots is not { } prior ||
            previous.ApplyingLocalTask || !previous.IsAttachedToVisualTree()) return;
        var ambiguous = prior.Values.GroupBy(t => t.Label).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        ambiguous.UnionWith(current.Values.GroupBy(t => t.Label).Where(g => g.Count() > 1).Select(g => g.Key));
        foreach (var (row, next) in current.ToArray())
        {
            if (next.Key is null || ambiguous.Contains(next.Label) || !prior.TryGetValue(row, out var old) ||
                old.Label != next.Label || old.Key != next.Key || old.Box.IsPressed || old.HasCapture() ||
                !old.Box.IsEffectivelyVisible || !old.Box.IsEffectivelyEnabled ||
                old.Box.Parent is not Grid from || next.Box.Parent is not Grid to ||
                from.Children.Count == 0 || to.Children.Count == 0 ||
                from.Children[0] != old.Box || to.Children[0] != next.Box) continue;
            old.Box.Click -= old.Click;
            next.Box.Click -= next.Click;
            from.Children.RemoveAt(0);
            old.Box.IsChecked = next.Box.IsChecked;
            to.Children[0] = old.Box;
            old.Box.Click += next.Click;
            current[row] = next with { Box = old.Box, HasCapture = old.HasCapture };
            prior.Remove(row);
        }
    }
}
