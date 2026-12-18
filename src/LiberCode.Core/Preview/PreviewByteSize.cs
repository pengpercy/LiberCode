using System.Globalization;

namespace LiberCode.Core.Preview;

/// <summary>Formats an actual file byte count for native preview presentation.</summary>
public static class PreviewByteSize
{
    private static readonly string[] ScaledUnits = ["KB", "MB", "GB", "TB"];

    public static string Format(long bytes, CultureInfo culture)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";

        var value = bytes / 1024m;
        for (var unit = 0; ; unit++)
        {
            var rounded = decimal.Round(value, 2, MidpointRounding.AwayFromZero);
            var digits = 2;
            if (rounded >= 10)
            {
                rounded = decimal.Round(value, 1, MidpointRounding.AwayFromZero);
                digits = 1;
                if (rounded >= 100)
                {
                    rounded = decimal.Round(value, 0, MidpointRounding.AwayFromZero);
                    digits = 0;
                }
            }

            // A rounded 1024 KB is displayed in the next unit instead.
            if (rounded < 1024 || unit == ScaledUnits.Length - 1)
                return rounded.ToString(digits switch { 2 => "F2", 1 => "F1", _ => "F0" }, culture) +
                    " " + ScaledUnits[unit];
            value /= 1024;
        }
    }
}
