using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

internal static partial class PreviewDialog
{
    public static Task<bool> EditSidebarSnoozePresetsAsync(Window owner, IReadOnlyList<SidebarSnoozePreset>? saved,
        Func<string, string?> write)
    {
        var dialog = Create("管理暂缓预设", "保存", out var body, out var accept, out var cancel,
            dialogName: "SidebarSnoozePresetEditor", acceptName: "SaveSidebarSnoozePresets",
            cancelName: "CancelSidebarSnoozePresets");
        dialog.Width = 405;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var defaults = new[]
        {
            new SidebarSnoozePreset(SidebarSnoozeMode.After, 30),
            new SidebarSnoozePreset(SidebarSnoozeMode.After, 60),
            new SidebarSnoozePreset(SidebarSnoozeMode.Tomorrow, 540)
        };
        var initial = saved ?? defaults;
        string[] options = ["未使用", "分钟后", "今天", "明天", "周日", "周一", "周二", "周三", "周四", "周五", "周六"];
        var controls = new List<(ComboBox Mode, TextBox Value)>();
        for (var i = 0; i < SidebarSnoozePresets.MaxRows; i++)
        {
            var row = i < initial.Count ? initial[i] : (SidebarSnoozePreset?)null;
            var mode = new ComboBox { Name = $"SidebarSnoozeMode{i}", ItemsSource = options.Select(UiText.T).ToArray(),
                SelectedIndex = row is { } kind ? (int)kind.Mode + 1 : 0 };
            var input = new TextBox { Name = $"SidebarSnoozeValue{i}", MaxLength = 5,
                Text = row is not { } preset ? "" : preset.Mode == SidebarSnoozeMode.After
                    ? preset.Minutes.ToString(CultureInfo.InvariantCulture)
                    : new TimeOnly(preset.Minutes / 60, preset.Minutes % 60).ToString("HH:mm", CultureInfo.InvariantCulture) };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,120"), ColumnSpacing = 8 };
            AutomationProperties.SetName(mode, string.Format(UiText.T("预设 {0} 类型"), i + 1));
            AutomationProperties.SetName(input, string.Format(UiText.T("预设 {0} 时间"), i + 1));
            Grid.SetColumn(input, 1);
            grid.Children.Add(mode);
            grid.Children.Add(input);
            controls.Add((mode, input));
            void Refresh()
            {
                input.IsEnabled = mode.SelectedIndex > 0;
                input.PlaceholderText = mode.SelectedIndex == 1 ? UiText.T("分钟（1–10080）") : "HH:mm";
            }
            mode.SelectionChanged += (_, _) => Refresh();
            Refresh();
            body.Children.Insert(body.Children.Count - 1, grid);
        }

        var feedback = new TextBlock { Name = "SidebarSnoozePresetFeedback", IsVisible = false, TextWrapping = TextWrapping.Wrap };
        var reset = new Button { Name = "ResetSidebarSnoozePresets", Content = UiText.T("恢复默认"), Classes = { "soft" } };
        body.Children.Insert(body.Children.Count - 1, feedback);
        body.Children.Insert(body.Children.Count - 1, reset);
        reset.Click += (_, _) => Commit(SidebarSnoozePresets.Defaults);
        accept.Click += (_, _) =>
        {
            var rows = new List<SidebarSnoozePreset>();
            foreach (var (mode, input) in controls)
            {
                if (mode.SelectedIndex == 0) continue;
                var kind = (SidebarSnoozeMode)(mode.SelectedIndex - 1);
                var minutes = kind == SidebarSnoozeMode.After
                    ? int.TryParse(input.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1
                    : TimeOnly.TryParseExact(input.Text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                        ? time.Hour * 60 + time.Minute : -1;
                var row = new SidebarSnoozePreset(kind, minutes);
                if (!row.IsValid)
                {
                    Show(UiText.T("请输入有效的分钟数或 HH:mm 时间。"));
                    input.Focus();
                    return;
                }
                rows.Add(row);
            }
            Commit(SidebarSnoozePresets.Write(rows));
        };
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Opened += (_, _) => controls[0].Mode.Focus();
        return dialog.ShowDialog<bool>(owner);

        void Commit(string value)
        {
            if (write(value) is { } error) Show(error);
            else dialog.Close(true);
        }
        void Show(string error)
        {
            feedback.Text = error;
            feedback.IsVisible = true;
        }
    }
}
