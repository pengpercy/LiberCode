using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

internal static partial class PreviewDialog
{
    public static Task<IReadOnlySet<string>?> ChooseSidebarProjectsAsync(Window owner, IReadOnlyList<ProjectOption> projects,
        Func<string, bool> isSelected)
    {
        var dialog = Create("筛选项目…", "应用筛选", out var body, out var apply, out var cancel);
        var list = new StackPanel { Spacing = 4 };
        var choices = new List<(string Id, CheckBox Box)>();
        var names = projects.Select(project => project.Name).GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects)
        {
            var details = string.IsNullOrEmpty(project.CheckoutLabel) ? project.Id : project.CheckoutLabel;
            var label = names.Contains(project.Name) ? $"{project.Name} · {details}" : project.Name;
            var box = new CheckBox
            {
                Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                IsChecked = isSelected(project.Id),
            };
            AutomationProperties.SetName(box, label);
            choices.Add((project.Id, box));
            list.Children.Add(box);
        }

        body.Children.Insert(1, new TextBlock
        {
            Text = UiText.T("不选项目时显示全部；只影响侧栏。"),
            TextWrapping = TextWrapping.Wrap,
            Classes = { "muted" },
        });
        body.Children.Insert(2, new ScrollViewer { MaxHeight = 320, Content = list });
        apply.Click += (_, _) => dialog.Close(choices.Where(choice => choice.Box.IsChecked == true)
            .Select(choice => choice.Id).ToHashSet(StringComparer.Ordinal));
        cancel.Click += (_, _) => dialog.Close();
        return dialog.ShowDialog<IReadOnlySet<string>?>(owner);
    }
}
