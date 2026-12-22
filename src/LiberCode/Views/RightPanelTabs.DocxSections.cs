using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private CancellationTokenSource? _docxSectionsAttempt;

    private async void OpenDocxSections(object? sender, RoutedEventArgs args)
    {
        if (_docxSectionsAttempt is not null || sender is not Button button || !button.IsEffectivelyVisible ||
            !button.IsEffectivelyEnabled || _workspace is not { } workspace ||
            workspace.CaptureDocxSectionLease() is not { } lease || TopLevel.GetTopLevel(button) is not Window owner ||
            !ReferenceEquals(TopLevel.GetTopLevel(this), owner)) return;
        using var attempt = new CancellationTokenSource();
        _docxSectionsAttempt = attempt;
        Window? dialog = null;
        bool Owns() => ReferenceEquals(_docxSectionsAttempt, attempt) && !attempt.IsCancellationRequested &&
            ReferenceEquals(_workspace, workspace) && owner.IsVisible && this.IsAttachedToVisualTree() &&
            ReferenceEquals(TopLevel.GetTopLevel(this), owner) && workspace.OwnsDocxSectionLease(lease);

        void Retire()
        {
            attempt.Cancel();
            if (dialog is { IsVisible: true }) dialog.Close();
        }

        void OnWorkspaceChanged(object? _, PropertyChangedEventArgs __)
        {
            if (!Owns()) Retire();
        }

        void OnOwnerClosed(object? _, EventArgs __) => Retire();
        void OnContextChanged(object? _, EventArgs __) => OnWorkspaceChanged(null, new(null));
        void OnDetached(object? _, VisualTreeAttachmentEventArgs __) => Retire();

        workspace.PropertyChanged += OnWorkspaceChanged;
        owner.Closed += OnOwnerClosed;
        DataContextChanged += OnContextChanged;
        DetachedFromVisualTree += OnDetached;
        args.Handled = true;
        try
        {
            var snapshot = await workspace.ReadDocxSectionsAsync(lease, attempt.Token);
            if (!Owns() || !owner.IsActive) return;
            dialog = CreateDocxSectionDialog(snapshot, Owns);
            await dialog.ShowDialog(owner);
        }
        finally
        {
            workspace.PropertyChanged -= OnWorkspaceChanged;
            owner.Closed -= OnOwnerClosed;
            DataContextChanged -= OnContextChanged;
            DetachedFromVisualTree -= OnDetached;
            if (ReferenceEquals(_docxSectionsAttempt, attempt)) _docxSectionsAttempt = null;
        }
    }

    private static Window CreateDocxSectionDialog(ObservedDocxSectionSnapshot? snapshot, Func<bool> owns)
    {
        const int pageSize = 128;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var paragraphs = new StackPanel { Spacing = 4 };
        var view = new ScrollViewer
        {
            Content = paragraphs, Focusable = true,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        var previous = Action("PreviousDocxSection", "上一段");
        var next = Action("NextDocxSection", "下一段");
        var last = Action("LastDocxSection", "最后一段");
        var close = Action("CloseDocxSections", "关闭");
        var dialog = new Window
        {
            Name = "DocxSectionTextPreview", Title = UiText.T("DOCX 分段纯文本"),
            Width = 700, Height = 570, MinWidth = 385, MinHeight = 280,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { previous, next, last, close } };
        var grid = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Children = { status, view, toolbar } };
        Grid.SetRow(view, 1);
        Grid.SetRow(toolbar, 2);
        dialog.Content = grid;
        var offset = 0;
        close.Click += (_, _) => dialog.Close();
        dialog.KeyDown += (_, key) =>
        {
            if (key.Key != Key.Escape) return;
            key.Handled = true;
            dialog.Close();
        };
        dialog.Opened += (_, _) => { if (snapshot is null) close.Focus(); else view.Focus(); };
        previous.Click += (_, _) => Present(Math.Max(0, offset - pageSize));
        next.Click += (_, _) => Present(offset + pageSize);
        last.Click += (_, _) => Present(snapshot is { TotalParagraphs: > 0 } ? (snapshot.TotalParagraphs - 1) / pageSize * pageSize : 0);
        Present(0);
        return dialog;

        void Present(int first)
        {
            if (!owns())
            {
                if (dialog.IsVisible) dialog.Close();
                return;
            }

            paragraphs.Children.Clear();
            if (snapshot is null || snapshot.TotalParagraphs == 0)
            {
                status.Text = UiText.T(snapshot is null ? "无法按段读取此 DOCX 快照。" : "快照没有可显示的正文段落。");
                previous.IsEnabled = next.IsEnabled = last.IsEnabled = false;
                return;
            }

            var page = snapshot.PageAt(first, pageSize);
            offset = page.FirstParagraph;
            foreach (var paragraph in page.Paragraphs)
                paragraphs.Children.Add(new TextBlock
                {
                    Name = "InspectorDocxSectionParagraph", Text = paragraph, TextWrapping = TextWrapping.Wrap
                });
            status.Text = string.Format(UiText.T("纯文本快照（不含 Word 版式）：第 {0}–{1} 段，共 {2} 段"),
                offset + 1, offset + page.Paragraphs.Count, page.TotalParagraphs);
            previous.IsEnabled = offset != 0;
            next.IsEnabled = last.IsEnabled = page.NextParagraph is not null;
            view.Offset = default;
        }

        static Button Action(string name, string label) => new() { Name = name, Content = UiText.T(label) };
    }
}
