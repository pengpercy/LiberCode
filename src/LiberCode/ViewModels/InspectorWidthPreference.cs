using System.Data.Common;
using System.Globalization;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const string InspectorWidthKey = "desktop.inspector-width";

    internal bool IsInspectorWidthPreferenceHostOpen => !IsOrchestrationClosing && !_hostLifetime.IsCancellationRequested;

    internal double? ReadInspectorWidthPreference()
    {
        try
        {
            var raw = PersistentEngine?.ReadSetting(InspectorWidthKey);
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var width) && IsSaneInspectorWidth(width)
                ? width : null;
        }
        catch (DbException) { return null; }
    }

    internal void WriteInspectorWidthPreference(double width)
    {
        if (!IsSaneInspectorWidth(width)) return;
        try { PersistentEngine?.WriteSetting(InspectorWidthKey, width.ToString("R", CultureInfo.InvariantCulture)); }
        catch (DbException)
        {
            // Local display preference is optional; a locked store must not break resizing.
        }
    }

    private static bool IsSaneInspectorWidth(double width) => double.IsFinite(width) && width is >= 360 and <= 16_384;
}
