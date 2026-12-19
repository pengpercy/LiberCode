using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

internal sealed class ProjectIconPicker : StackPanel
{
    private static readonly string[] PopularIcons =
    [
        "folder-code", "code-2", "terminal", "globe-2", "server", "database", "bot", "sparkles",
        "smartphone", "monitor", "cloud-cog", "package", "book-open", "flask-conical", "shield-check", "rocket",
        "gamepad-2", "music", "image", "shopping-bag", "git-branch", "workflow", "wrench", "layers-3"
    ];

    private static readonly (string Emoji, string Label)[] Emojis =
    [
        ("💻", "电脑"), ("🛠️", "工具"), ("🚀", "火箭"), ("🤖", "机器人"), ("✨", "闪光"), ("⚡", "闪电"),
        ("🌐", "网页"), ("📱", "手机"), ("🖥️", "台式电脑"), ("⌨️", "键盘"), ("⚙️", "齿轮"), ("🗄️", "数据库"),
        ("☁️", "云端"), ("📦", "包裹"), ("📚", "书籍"), ("🧪", "试管"), ("🔒", "锁"), ("🎮", "游戏"),
        ("🎵", "音乐"), ("🎬", "电影"), ("🖼️", "图片"), ("🛍️", "购物"), ("🔥", "火焰"), ("💡", "创意"),
        ("🧩", "拼图"), ("📊", "图表"), ("🧠", "大脑"), ("🦄", "独角兽"), ("🐙", "章鱼"), ("🌱", "幼苗")
    ];

    private readonly ProjectIconAppearance _automatic;
    private readonly ProjectBadge _monogramPreview = new() { Width = 48, Height = 48 };
    private readonly TextBox _search = new() { Classes = { "compact" }, PlaceholderText = UiText.T("搜索全部 Lucide 图标") };
    private readonly TextBox _letters = new() { Classes = { "compact" } };
    private readonly TextBox _customColor = new() { Name = "ProjectIconCustomColor", Classes = { "compact" },
        PlaceholderText = "#RRGGBB" };
    private readonly Slider _customHue = new() { Name = "ProjectIconCustomHue", Minimum = 0, Maximum = 360,
        SmallChange = 1, LargeChange = 15, IsEnabled = false };
    private bool _syncingColor;
    private HsvColor? _customColorSeed;
    private string? _lastHueHex;
    private bool _customColorInvalid;
    private readonly TextBlock _invalidColor = new() { Classes = { "muted" }, IsVisible = false,
        Text = UiText.T("请输入六位十六进制颜色。") };
    private readonly TextBox _customEmoji = new() { Classes = { "compact" }, PlaceholderText = UiText.T("粘贴表情") };
    private readonly Button _save = new() { Classes = { "primary" }, Content = UiText.T("保存图标") };
    private readonly ListBox _colors = ChoiceGrid("图标颜色", 26);
    private readonly ListBox _icons = ChoiceGrid("图标", 43);
    private readonly ListBox _emojis = ChoiceGrid("表情", 43);
    private readonly TextBlock _noIcons = new()
    {
        Text = UiText.T("未找到图标。"), Classes = { "muted" }, HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 28, 0, 0), IsHitTestVisible = false
    };
    private readonly Control _colorsSection;
    private readonly Control _iconsSection;
    private readonly Control _emojiSection;
    private readonly Control _monogramSection;
    private readonly RadioButton _iconMode;
    private readonly RadioButton _emojiMode;
    private readonly RadioButton _monogramMode;
    private string _icon;
    private string _emoji;
    private string _color;
    private bool _refreshingIcons;
    private bool _refreshingEmoji;
    private ProjectIconKind _mode;
    private ProjectIconAppearance? _draft;

    internal ProjectIconPicker(ProjectOption project, Action<ProjectIconAppearance?> close)
    {
        _automatic = ProjectIconAppearance.FromProjectName(project.Name);
        var current = project.CustomIcon;
        _mode = current?.Kind switch
        {
            ProjectIconKind.Emoji => ProjectIconKind.Emoji,
            ProjectIconKind.Monogram => ProjectIconKind.Monogram,
            _ => ProjectIconKind.Symbol
        };
        _icon = current?.Kind == ProjectIconKind.Symbol ? current.Value : PopularIcons[0];
        _emoji = current?.Kind == ProjectIconKind.Emoji ? current.Value : Emojis[0].Emoji;
        var storedColor = current?.Kind is ProjectIconKind.Symbol or ProjectIconKind.Monogram ? current.Color : null;
        if (ProjectIconCustomColor.TryRead(storedColor, out var custom))
        {
            _color = ProjectIconCustomColor.Format(custom);
            _customColor.Text = _color;
            _customColorSeed = custom.ToHsv();
            _customHue.Value = _customColorSeed.Value.H;
            _customHue.IsEnabled = true;
        }
        else
            _color = ProjectIconPalette.Colors.Any(color => color.Name == storedColor) ? storedColor! : _automatic.Color;
        _letters.Text = current?.Kind == ProjectIconKind.Monogram ? current.Value : _automatic.Value;
        Spacing = 12;
        Margin = new Thickness(18);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetName(this, UiText.T("选择项目图标"));
        AutomationProperties.SetName(_search, UiText.T("搜索 Lucide 图标"));
        AutomationProperties.SetName(_letters, UiText.T("字母"));
        AutomationProperties.SetName(_customEmoji, UiText.T("自定义表情"));

        _iconMode = ModeButton("图标", ProjectIconKind.Symbol);
        _emojiMode = ModeButton("表情", ProjectIconKind.Emoji);
        _monogramMode = ModeButton("字母标记", ProjectIconKind.Monogram);
        var modes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { _iconMode, _emojiMode, _monogramMode } };
        AutomationProperties.SetName(modes, UiText.T("图标类型"));
        _colors.ItemsSource = ProjectIconPalette.Colors.Select(color => Choice(
            new ProjectIconAppearance(ProjectIconKind.Monogram, "●", color.Name), UiText.T(color.Label), 18)).ToArray();
        _colors.SelectedIndex = Array.FindIndex(ProjectIconPalette.Colors, color => color.Name == _color);
        AutomationProperties.SetName(_customColor, UiText.T("自定义颜色"));
        AutomationProperties.SetName(_customHue, UiText.T("色相"));
        _colorsSection = new StackPanel { Spacing = 5, Children =
            { Label("颜色"), _colors, Label("自定义颜色"), _customColor, _customHue, _invalidColor } };

        _icons.Height = 250;
        _iconsSection = new StackPanel
        {
            Spacing = 8, Children = { _search, new Grid { Children = { _icons, _noIcons } } }
        };
        _emojis.ItemsSource = Emojis.Select(emoji => Choice(new(ProjectIconKind.Emoji, emoji.Emoji), UiText.T(emoji.Label), 27)).ToArray();
        _emojis.SelectedIndex = Array.FindIndex(Emojis, emoji => emoji.Emoji == _emoji);
        _emojiSection = new StackPanel { Spacing = 8, Children = { _emojis, Label("或粘贴任意表情"), _customEmoji } };

        var letters = new StackPanel
        {
            Spacing = 5, Children = { Label("字母"), _letters, Label("输入一个或两个字母或数字。") }
        };
        var monogram = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14 };
        Grid.SetColumn(letters, 1);
        monogram.Children.Add(_monogramPreview);
        monogram.Children.Add(letters);
        _monogramSection = monogram;

        var cancel = new Button { Classes = { "soft" }, Content = UiText.T("取消") };
        _save.Click += (_, _) => { if (_draft is { } draft) close(draft); };
        cancel.Click += (_, _) => close(null);
        Children.Add(new TextBlock { Text = UiText.T("选择项目图标"), FontSize = 16, FontWeight = FontWeight.SemiBold });
        Children.Add(Label("选择图标、表情或字母标记。"));
        Children.Add(modes);
        Children.Add(_colorsSection);
        Children.Add(_iconsSection);
        Children.Add(_emojiSection);
        Children.Add(_monogramSection);
        Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8, Children = { cancel, _save }
        });
        _colors.SelectionChanged += (_, _) =>
        {
            if (_syncingColor || SelectedChoice(_colors) is not { } swatch) return;
            _syncingColor = true;
            try
            {
                _customColorSeed = null;
                _lastHueHex = null;
                _customColor.Text = "";
                _customColorInvalid = _invalidColor.IsVisible = _customHue.IsEnabled = false;
            }
            finally { _syncingColor = false; }
            SetPickerColor(swatch.Color);
        };
        _customColor.TextChanged += (_, _) =>
        {
            if (_syncingColor || _lastHueHex is { } derived && _customColor.Text == derived) return;
            _lastHueHex = null;
            _syncingColor = true;
            try
            {
                _colors.SelectedIndex = -1;
                var validColor = ProjectIconCustomColor.TryRead(_customColor.Text, out var color);
                _customColorInvalid = _invalidColor.IsVisible = !validColor;
                _customHue.IsEnabled = validColor;
                _customColorSeed = validColor ? color.ToHsv() : null;
                if (validColor)
                {
                    _customHue.Value = _customColorSeed!.Value.H;
                    SetPickerColor(ProjectIconCustomColor.Format(color));
                }
                else UpdateDraft();
            }
            finally { _syncingColor = false; }
        };
        _customHue.ValueChanged += (_, _) =>
        {
            if (_syncingColor || _customColorSeed is not { } hsv) return;
            var hex = ProjectIconCustomColor.Format(new HsvColor(1, _customHue.Value, hsv.S, hsv.V).ToRgb());
            _syncingColor = true;
            try { _lastHueHex = _customColor.Text = hex; }
            finally { _syncingColor = false; }
            SetPickerColor(hex);
        };
        _icons.SelectionChanged += (_, _) =>
        {
            if (!_refreshingIcons && SelectedChoice(_icons) is { } icon)
            {
                _icon = icon.Value;
                UpdateDraft();
            }
        };
        _emojis.SelectionChanged += (_, _) =>
        {
            if (!_refreshingEmoji && SelectedChoice(_emojis) is { } emoji)
            {
                _emoji = emoji.Value;
                UpdateDraft();
            }
        };
        _search.TextChanged += (_, _) => RefreshIcons();
        _search.AddHandler(KeyDownEvent, ClearSearchOnEscape, RoutingStrategies.Tunnel);
        _letters.TextChanged += (_, _) => UpdateDraft();
        _customEmoji.TextChanged += (_, _) =>
        {
            if (ProjectIconAppearance.FirstEmoji(_customEmoji.Text) is not { } emoji) return;
            _emoji = emoji;
            _refreshingEmoji = true;
            _emojis.SelectedIndex = Array.FindIndex(Emojis, option => option.Emoji == emoji);
            _refreshingEmoji = false;
            UpdateDraft();
        };
        RefreshIcons();
        UpdateDraft();
    }

    internal void FocusInitialControl() => (_mode switch
    {
        ProjectIconKind.Emoji => (Control)_emojiMode,
        ProjectIconKind.Monogram => _monogramMode,
        _ => _iconMode
    }).Focus();

    private RadioButton ModeButton(string label, ProjectIconKind mode)
    {
        var button = new RadioButton { GroupName = "ProjectIconType", Content = UiText.T(label), IsChecked = _mode == mode, Width = 90 };
        button[!ThemeProperty] = new DynamicResourceExtension("PermissionSegmentTheme");
        button.IsCheckedChanged += (_, _) =>
        {
            if (button.IsChecked != true) return;
            _mode = mode;
            UpdateDraft();
        };
        return button;
    }

    private static TextBlock Label(string text) => new() { Text = UiText.T(text), Classes = { "muted" }, FontSize = 12 };

    private static ListBoxItem Choice(ProjectIconAppearance icon, string label, double size)
    {
        var item = new ListBoxItem
        {
            Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, DataContext = icon,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Content = new ProjectBadge { Width = size, Height = size, Appearance = icon }
        };
        AutomationProperties.SetName(item, label);
        ToolTip.SetTip(item, label);
        return item;
    }

    private static ListBox ChoiceGrid(string label, double size)
    {
        var list = new ListBox
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { ItemWidth = size, ItemHeight = size }),
            Background = Brushes.Transparent, BorderThickness = default, Padding = default,
            SelectionMode = SelectionMode.Single
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, UiText.T(label));
        return list;
    }

    private static ProjectIconAppearance? SelectedChoice(ListBox list) =>
        (list.SelectedItem as ListBoxItem)?.DataContext as ProjectIconAppearance;

    private void ClearSearchOnEscape(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && !string.IsNullOrEmpty(_search.Text))
        {
            _search.Clear();
            args.Handled = true;
        }
    }

    private void RefreshIcons()
    {
        var query = Regex.Replace((_search.Text ?? "").Trim().ToLowerInvariant(), @"\s+", "-");
        var names = query.Length == 0 ? PopularIcons : ProjectLucideIcons.SearchNames
            .Where(name => name.Contains(query, StringComparison.Ordinal)).Take(60).ToArray();
        var displayName = ProjectIconAppearance.LucideName(_icon);
        _refreshingIcons = true;
        _icons.ItemsSource = names.Select(name => Choice(new(ProjectIconKind.Symbol, name, _color),
            string.Join(' ', name.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..])), 20)).ToArray();
        _icons.SelectedIndex = Array.IndexOf(names, displayName);
        _noIcons.IsVisible = names.Length == 0;
        _refreshingIcons = false;
    }

    private void SetPickerColor(string color)
    {
        _color = color;
        foreach (var item in _icons.Items.OfType<ListBoxItem>())
            if (item.Content is ProjectBadge { Appearance: { } icon } badge)
                badge.Appearance = icon with { Color = _color };
        UpdateDraft();
    }

    private void UpdateDraft()
    {
        _iconsSection.IsVisible = _mode == ProjectIconKind.Symbol;
        _emojiSection.IsVisible = _mode == ProjectIconKind.Emoji;
        _monogramSection.IsVisible = _mode == ProjectIconKind.Monogram;
        _colorsSection.IsVisible = !_emojiSection.IsVisible;

        var letters = (_letters.Text ?? "").Normalize(NormalizationForm.FormKC).Trim().ToUpperInvariant();
        var valid = ProjectIconAppearance.IsValidMonogram(letters);
        _draft = _mode switch
        {
            ProjectIconKind.Symbol when !_customColorInvalid => new(_mode, _icon, _color),
            ProjectIconKind.Emoji => new(_mode, _emoji),
            ProjectIconKind.Monogram when valid && !_customColorInvalid => new(_mode, letters, _color),
            _ => null
        };
        _monogramPreview.Appearance = new(ProjectIconKind.Monogram, valid ? letters : _automatic.Value, _color);
        _save.IsEnabled = _draft is not null;
    }
}
