using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>A bounded read-only hover projection; never persisted as the task's result.</summary>
public readonly record struct NativeAgentResultPreview(string Text, bool IsOmitted)
{
    public const int MaximumDisplayCharacters = 280;

    public string DisplayText => IsOmitted ? Text + "…" : Text;

    public static NativeAgentResultPreview FromSummary(string? summary)
    {
        if (string.IsNullOrEmpty(summary)) return new("", false);
        var preview = new StringBuilder(Math.Min(summary.Length, MaximumDisplayCharacters));
        var gap = false;
        foreach (var rune in summary.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                gap = preview.Length > 0;
                continue;
            }
            if (preview.Length + rune.Utf16SequenceLength + (gap ? 1 : 0) > MaximumDisplayCharacters)
            {
                // Keep the explicit omission marker inside the same cap and
                // don't split a supplementary scalar when making room for it.
                if (preview.Length == MaximumDisplayCharacters)
                {
                    preview.Length -= char.IsLowSurrogate(preview[^1]) ? 2 : 1;
                    if (preview.Length > 0 && preview[^1] == ' ') preview.Length--;
                }
                return new(preview.ToString(), true);
            }
            if (gap) preview.Append(' ');
            preview.Append(rune.ToString());
            gap = false;
        }
        return new(preview.ToString(), false);
    }
}
