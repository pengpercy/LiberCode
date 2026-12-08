using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

internal static partial class PreviewDialog
{
    public static Task<DateTimeOffset?> AskThreadSnoozeAsync(Window owner)
    {
        string Label(string zh, string en) => UiText.IsEnglish ? en : zh;
        var dialog = Create(Label("自定义暂缓", "Custom snooze"), "确认", out var body, out var accept, out var cancel);
        dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var mode = new ComboBox { Name = "SnoozeMode", ItemsSource = new[] { Label("按时长", "By duration"), Label("按日期", "By date") }, SelectedIndex = 0 };
        AutomationProperties.SetName(mode, Label("暂缓方式", "Snooze mode"));
        var amount = Input("SnoozeAmount", Label("时长", "Duration"), "60");
        var unit = new ComboBox { Name = "SnoozeUnit", ItemsSource = new[] { Label("分钟", "Minutes"), Label("小时", "Hours"), Label("天", "Days") }, SelectedIndex = 0 };
        AutomationProperties.SetName(unit, Label("时长单位", "Duration unit"));
        var tomorrow = DateTimeOffset.Now.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var date = Input("SnoozeDate", Label("日期（YYYY-MM-DD）", "Date (YYYY-MM-DD)"), tomorrow);
        var time = Input("SnoozeTime", Label("时间（HH:mm）", "Time (HH:mm)"), "09:00");
        var relative = new StackPanel { Spacing = 6, Children = { amount, unit } };
        var calendar = new StackPanel { Spacing = 6, IsVisible = false, Children = { date, time } };
        var error = new TextBlock { IsVisible = false, TextWrapping = TextWrapping.Wrap, Text = Label("请输入有效的未来时间。", "Enter a valid time in the future.") };
        body.Children.Insert(1, mode);
        body.Children.Insert(2, relative);
        body.Children.Insert(3, calendar);
        body.Children.Insert(4, error);
        mode.SelectionChanged += (_, _) =>
        {
            relative.IsVisible = mode.SelectedIndex == 0;
            calendar.IsVisible = mode.SelectedIndex == 1;
            error.IsVisible = false;
        };
        accept.Name = "ConfirmSnooze";
        accept.Click += (_, _) =>
        {
            var confirmed = DateTimeOffset.UtcNow;
            var wake = mode.SelectedIndex switch
            {
                0 => CustomThreadSnooze.FromDuration(amount.Text, (ThreadSnoozeUnit)unit.SelectedIndex, confirmed),
                1 => CustomThreadSnooze.FromLocalCalendar(date.Text, time.Text, confirmed, TimeZoneInfo.Local),
                _ => null
            };
            if (wake is { } until) dialog.Close(until);
            else error.IsVisible = true;
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => amount.Focus();
        return dialog.ShowDialog<DateTimeOffset?>(owner);

        static TextBox Input(string name, string label, string value)
        {
            var input = new TextBox { Name = name, PlaceholderText = label, Text = value, MaxLength = 32 };
            AutomationProperties.SetName(input, label);
            return input;
        }
    }
}
