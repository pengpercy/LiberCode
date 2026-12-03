using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed class InlineFileChip : ContentControl
{
    public static readonly StyledProperty<InlineFileReference?> FileProperty =
        AvaloniaProperty.Register<InlineFileChip, InlineFileReference?>(nameof(File));

    public InlineFileReference? File
    {
        get => GetValue(FileProperty);
        set => SetValue(FileProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FileProperty)
            Content = File is { } file ? Create(file) : null;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize);
        if (Content is InlineLinkButton link)
            TextBlock.SetBaselineOffset(this, TextBlock.GetBaselineOffset(link));
        return size;
    }

    internal static string DisplayLabel(InlineFileReference file)
    {
        var range = file.LineRange?.TrimStart('L');
        return string.IsNullOrEmpty(range) ? file.FileName : $"{file.FileName}:{range}";
    }

    private Button Create(InlineFileReference file)
    {
        var name = new TextBlock { Text = DisplayLabel(file), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        var icon = new SymbolIcon { IconKey = "FileIcon", Classes = { "icon", "xs" }, VerticalAlignment = VerticalAlignment.Center };
        icon[!SymbolIcon.StrokeProperty] = new DynamicResourceExtension("InlineFileLinkBrush");
        var link = new InlineLinkButton(name)
        {
            Classes = { "soft" },
            Height = 23,
            MinHeight = 0,
            Padding = new Thickness(6, 1),
            Margin = new Thickness(2, 0),
            CornerRadius = new CornerRadius(5),
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { icon, name } }
        };
        link[!Button.BackgroundProperty] = new DynamicResourceExtension("ComposerControlBrush");
        link[!Button.BorderBrushProperty] = new DynamicResourceExtension("BorderHairlineBrush");
        link.BorderThickness = new Thickness(1);
        var tip = new TextBlock
        {
            Classes = { "mono" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 490, FontSize = 11,
            Text = string.IsNullOrEmpty(file.FileSizeLabel) ? file.FullPath : $"{file.FullPath} · {file.FileSizeLabel}"
        };
        ToolTip.SetTip(link, tip);
        ToolTip.SetPlacement(link, PlacementMode.Top);
        ToolTip.SetShowDelay(link, 600);
        link.Click += (_, _) => OpenFile(file);
        link.ContextRequested += (_, args) =>
        {
            ToolTip.SetIsOpen(link, false);
            var menu = new ContextMenu
            {
                MinWidth = 292,
                Padding = new Thickness(4)
            };
            menu[!ContextMenu.BackgroundProperty] = new DynamicResourceExtension("SurfaceCardBrush");
            menu[!ContextMenu.BorderBrushProperty] = new DynamicResourceExtension("BorderHairlineBrush");
            menu.BorderThickness = new Thickness(1);
            if (file.FileTypeBadge == "PNG")
                Add(menu, "预览媒体", () => OpenFile(file));
            Add(menu, "在首选编辑器中打开", () => ShowFileAction(file, "编辑器打开预览"));
            if (file.FileTypeBadge is "PNG" or "HTML")
                Add(menu, "在集成浏览器中打开", () =>
                {
                    if (Workspace is { } workspace)
                    {
                        workspace.PreviewAddress = new Uri(file.FullPath).AbsoluteUri;
                        workspace.RefreshPreviewCommand.Execute(null);
                        workspace.SelectInspectorTabCommand.Execute("Preview");
                    }
                });
            Add(menu, OperatingSystem.IsMacOS() ? "在 Finder 中显示" : "在文件管理器中显示",
                () => ShowFileAction(file, "文件位置预览"));
            // Copy is real. Editor and file-manager entries keep the prototype inside LiberCode.
            var relative = Path.GetRelativePath(DemoConversation.Root, file.FullPath);
            if (!relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && relative != "..")
                Add(menu, "复制相对路径", () => Copy(relative));
            Add(menu, "复制完整路径", () => Copy(file.FullPath));
            menu.Open(link);
            args.Handled = true;
        };
        return link;
    }

    private MainWindowViewModel? Workspace => TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel;

    private void OpenFile(InlineFileReference file)
    {
        if (Workspace is not { } workspace)
            return;
        workspace.ShowInspectorFeedback("");
        workspace.OpenFileInRightPanelCommand.Execute(file);
    }

    private void ShowFileAction(InlineFileReference file, string message)
    {
        OpenFile(file);
        Workspace?.ShowInspectorFeedback(message);
    }

    private static void Add(ContextMenu menu, string label, Action action)
    {
        var item = new MenuItem { Header = UiText.T(label) };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private async void Copy(string value)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(value);
    }
}
