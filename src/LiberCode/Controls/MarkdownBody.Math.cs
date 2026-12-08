using Avalonia.Controls;
using Avalonia.Media;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    private FindTextBlock BuildNativeDisplayMath(string tex)
    {
        var block = new FindTextBlock
        {
            Text = tex, SelectionOwner = this, FindQuery = FindQuery, FontStyle = FontStyle.Italic,
            TextWrapping = TextWrapping.Wrap, Classes = { "markdownProse", "markdownDisplayMath" },
        };
        _findBlocks.Add(block);
        return block;
    }
}
