using System.Globalization;
using Avalonia.Data.Converters;
using LiberCode.Core.Orchestration;

namespace LiberCode.Views;

public partial class Composer
{
    public static IMultiValueConverter SendRowEnabled { get; } = new SendRowEnabledConverter();

    private sealed class SendRowEnabledConverter : IMultiValueConverter
    {
        public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
            values is [string text, int count, bool canWrite, bool question, bool stopping, bool routeEnabled] &&
            ComposerSendRowPolicy.CanSubmit(text, count, canWrite, question, stopping, routeEnabled);
    }
}
