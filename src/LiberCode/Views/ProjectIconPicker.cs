using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

internal sealed class ProjectIconPicker : Window
{
    private static readonly (string Key, string Label)[] Symbols =
    [
        ("FolderGit2Icon", "文件夹"), ("CodeIcon", "代码"), ("TerminalIcon", "终端"), ("GlobeIcon", "网页"),
        ("BotIcon", "机器人"), ("StarIcon", "星标"), ("DeviceIcon", "设备"), ("MonitorIcon", "显示器"),
        ("CloudUploadIcon", "云端"), ("BranchIcon", "分支"), ("LockIcon", "锁"), ("ShieldIcon", "盾牌"),
        ("ChartIcon", "图表"), ("BoltIcon", "闪电"), ("SettingsIcon", "设置"), ("FileIcon", "文件")
    ];

    private static readonly string[] Emojis =
        ["💻", "🛠️", "🚀", "🤖", "✨", "⚡", "🌐", "📱", "🖥️", "⚙️", "🗄️", "☁️", "📦", "📚", "🧪", "🔒",
            "🎮", "🎵", "🎬", "🖼️", "🔥", "💡", "🧩", "📊", "🧠", "🦄", "🐙", "🌱"];

    private readonly ProjectIconAppearance _automatic;
    private readonly ProjectBadge _preview = new() { Width = 42, Height = 42 };
    private readonly Button _save = new() { Classes = { "primary" }, IsDefault = true, Content = UiText.T("保存") };
    private readonly ListBox _colors;
    private readonly ListBox _symbols;
    private readonly ListBox _emojis;
    private readonly StackPanel _monogramSection;
    private readonly TextBox _letters;
    private readonly ComboBox _kind;
    private ProjectIconAppearance? _draft;

    internal ProjectIconPicker(ProjectOption project)
    {
        _automatic = ProjectIconAppearance.FromProjectName(project.Name);
        var current = project.CustomIcon;
        Title = UiText.T("选择项目图标");
        Width = 448;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // Keep edits in the dialog until Save so closing it leaves the project untouched.
        _kind = new ComboBox
        {
            Classes = { "compact" }, ItemsSource = new[] { UiText.T("符号"), UiText.T("表情"), UiText.T("字母") },
            SelectedIndex = current?.Kind switch { ProjectIconKind.Emoji => 1, ProjectIconKind.Monogram => 2, _ => 0 }
        };
        AutomationProperties.SetName(_kind, UiText.T("图标类型"));
        _colors = ChoiceGrid("颜色", ProjectIconPalette.Colors.Select(color => Choice(
            new ProjectIconAppearance(ProjectIconKind.Monogram, "●", color.Name), color.Label, 17)).ToArray());
        _colors.SelectedIndex = Math.Max(0, Array.FindIndex(ProjectIconPalette.Colors,
            color => color.Name == (current?.Kind is ProjectIconKind.Monogram or ProjectIconKind.Symbol ? current.Color : _automatic.Color)));
        _symbols = ChoiceGrid("符号", Symbols.Select(symbol => Choice(new(ProjectIconKind.Symbol, symbol.Key, "gray"), symbol.Label)).ToArray());
        _symbols.SelectedIndex = current?.Kind == ProjectIconKind.Symbol
            ? Math.Max(0, Array.FindIndex(Symbols, symbol => symbol.Key == current.Value)) : 0;
        _emojis = ChoiceGrid("表情", Emojis.Select(emoji => Choice(new(ProjectIconKind.Emoji, emoji), emoji)).ToArray());
        _emojis.SelectedIndex = current?.Kind == ProjectIconKind.Emoji ? Math.Max(0, Array.IndexOf(Emojis, current.Value)) : 0;

        _letters = new TextBox
        {
            Classes = { "compact" }, Text = current?.Kind == ProjectIconKind.Monogram ? current.Value : _automatic.Value,
            MaxLength = 24, Width = 120, HorizontalAlignment = HorizontalAlignment.Left
        };
        AutomationProperties.SetName(_letters, UiText.T("字母"));
        _monogramSection = new StackPanel
        {
            Spacing = 6,
            Children = { _letters, new TextBlock { Text = UiText.T("输入一个或两个字母、数字或汉字。"), Classes = { "muted" }, FontSize = 12 } }
        };

        var cancel = new Button { IsCancel = true, Classes = { "soft" }, Content = UiText.T("取消") };
        _save.Click += (_, _) => Close(_draft);
        cancel.Click += (_, _) => Close();
        Content = new StackPanel
        {
            Spacing = 12, Margin = new Thickness(18),
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 12,
                    Children = { _preview, new TextBlock { Text = project.Name, FontWeight = FontWeight.SemiBold,
                        FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 350, VerticalAlignment = VerticalAlignment.Center } }
                },
                _kind, _colors, _symbols, _emojis, _monogramSection,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { cancel, _save }
                }
            }
        };
        _kind.SelectionChanged += (_, _) => UpdateDraft();
        _colors.SelectionChanged += (_, _) => UpdateDraft();
        _symbols.SelectionChanged += (_, _) => UpdateDraft();
        _emojis.SelectionChanged += (_, _) => UpdateDraft();
        _letters.TextChanged += (_, _) => UpdateDraft();
        UpdateDraft();
    }

    private static ListBoxItem Choice(ProjectIconAppearance icon, string label, double size = 23)
    {
        var item = new ListBoxItem
        {
            Padding = new Thickness(5), DataContext = icon,
            Content = new ProjectBadge { Width = size, Height = size, Appearance = icon }
        };
        var name = UiText.T(label);
        AutomationProperties.SetName(item, name);
        ToolTip.SetTip(item, name);
        return item;
    }

    private static ListBox ChoiceGrid(string label, IReadOnlyList<ListBoxItem> items)
    {
        var list = new ListBox
        {
            ItemsSource = items, ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel()),
            Background = Brushes.Transparent, BorderThickness = default
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, UiText.T(label));
        return list;
    }

    private void UpdateDraft()
    {
        _symbols.IsVisible = _kind.SelectedIndex == 0;
        _emojis.IsVisible = _kind.SelectedIndex == 1;
        _monogramSection.IsVisible = _kind.SelectedIndex == 2;
        _colors.IsVisible = !_emojis.IsVisible;

        var color = (_colors.SelectedItem as ListBoxItem)?.DataContext is ProjectIconAppearance swatch
            ? swatch.Color : _automatic.Color;
        var letters = (_letters.Text ?? "").Normalize(NormalizationForm.FormKC).Trim().ToUpperInvariant();
        var glyphs = ProjectIconAppearance.Glyphs(letters).ToArray();
        _draft = _kind.SelectedIndex switch
        {
            0 when (_symbols.SelectedItem as ListBoxItem)?.DataContext is ProjectIconAppearance symbol => symbol with { Color = color },
            1 when (_emojis.SelectedItem as ListBoxItem)?.DataContext is ProjectIconAppearance emoji => emoji,
            2 when glyphs.Length is 1 or 2 && glyphs.All(ProjectIconAppearance.IsMonogramLetter) => new(ProjectIconKind.Monogram, letters, color),
            _ => null
        };
        _preview.Appearance = _draft ?? _automatic with { Color = color };
        _save.IsEnabled = _draft is not null;
    }
}
