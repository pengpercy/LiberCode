using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Styling;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

/// <summary>Styles the retained command as native selectable text without executing or linking it.</summary>
public sealed class ShellCommandAppearance : AvaloniaObject
{
    public static readonly AttachedProperty<string?> SourceProperty =
        AvaloniaProperty.RegisterAttached<ShellCommandAppearance, FindTextBlock, string?>("Source");

    private static readonly ConditionalWeakTable<FindTextBlock, CommandBinding> Bindings = new();
    private static readonly IBrush?[] Dark = Palette(0xd2a8ff, 0xff7b72, 0x79c0ff, 0xa5d6ff, 0xffa657, 0xff7b72, 0x8b949e, 0x79c0ff);
    private static readonly IBrush?[] Light = Palette(0x8250df, 0xcf222e, 0x0969da, 0x0a3069, 0x953800, 0xcf222e, 0x57606a, 0x0550ae);

    static ShellCommandAppearance() => SourceProperty.Changed.AddClassHandler<FindTextBlock>((block, _) =>
        Bindings.GetValue(block, static target => new CommandBinding(target)).Load(GetSource(block)));

    public static string? GetSource(FindTextBlock block) => block.GetValue(SourceProperty);
    public static void SetSource(FindTextBlock block, string? value) => block.SetValue(SourceProperty, value);

    private static IBrush?[] Palette(params uint[] colors) =>
        [null, .. colors.Select(rgb => new SolidColorBrush(Color.FromUInt32(0xff000000 | rgb)))];

    private sealed class CommandBinding
    {
        private readonly FindTextBlock _block;
        private IReadOnlyList<ShellCommandToken> _tokens = [];

        public CommandBinding(FindTextBlock block)
        {
            _block = block;
            block.ActualThemeVariantChanged += (_, _) => Refresh();
        }

        public void Load(string? command)
        {
            _tokens = ShellCommandHighlight.Tokenize(command);
            Refresh();
        }

        private void Refresh()
        {
            var palette = _block.ActualThemeVariant == ThemeVariant.Dark ? Dark : Light;
            var start = _block.SelectionStart;
            var end = _block.SelectionEnd;
            var inlines = new InlineCollection();
            var length = 0;
            foreach (var token in _tokens)
            {
                var run = new Run(token.Text);
                if (palette[(int)token.Kind] is { } foreground) run.Foreground = foreground;
                inlines.Add(run);
                length += token.Text.Length;
            }
            _block.Inlines = inlines;
            _block.SelectionStart = Math.Clamp(start, 0, length);
            _block.SelectionEnd = Math.Clamp(end, 0, length);
        }
    }
}
