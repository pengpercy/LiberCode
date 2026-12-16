namespace LiberCode.Core.Appearance;

public sealed record TypographyPreferences(
    double BaseFontSize = 16,
    double? CodeFontSize = null,
    double? TerminalFontSize = null,
    bool CodeWordBreak = false)
{
    public ResolvedTypography Resolve()
    {
        var basis = Normalize(BaseFontSize, 16, 11, 22);
        return new(
            basis,
            Normalize(CodeFontSize ?? 12 * (basis / 16), 12, 8, 18),
            Normalize(TerminalFontSize ?? 10.5 * (basis / 16), 10.5, 6, 14, 0.5),
            CodeWordBreak,
            CodeFontSize.HasValue,
            TerminalFontSize.HasValue);
    }

    private static double Normalize(double value, double fallback, double min, double max, double step = 1)
    {
        if (!double.IsFinite(value)) return fallback;
        value = Math.Clamp(value, min, max);
        return Math.Floor(value / step + 0.5) * step;
    }
}

public sealed record ResolvedTypography(
    double BaseFontSize,
    double CodeFontSize,
    double TerminalFontSize,
    bool CodeWordBreak,
    bool IsCodeFontSizeCustom,
    bool IsTerminalFontSizeCustom);
