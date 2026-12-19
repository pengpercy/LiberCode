using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private void WirePullRequestSavedViews()
    {
        var trigger = PrSavedViewsButton;
        var title = new TextBlock { Text = UiText.T("已保存的 PR 视图"), FontWeight = FontWeight.SemiBold };
        var choices = new StackPanel { Spacing = 2 };
        var empty = new TextBlock { Text = UiText.T("还没有保存的视图。"), Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
        var field = new TextBox
        {
            Name = "PrSavedViewName", Classes = { "compact" }, MaxLength = 64,
            PlaceholderText = UiText.T("视图名称"), HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(field, UiText.T("视图名称"));
        var save = new Button
        {
            Name = "SavePrCurrentViewButton", Classes = { "soft" }, Content = UiText.T("保存当前视图"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(save, UiText.T("保存当前视图"));
        var feedback = new TextBlock { IsVisible = false, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        var content = new StackPanel
        {
            Width = 230, Spacing = 6,
            Children =
            {
                title,
                new ScrollViewer { Content = choices, MaxHeight = 160, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto },
                empty, field, save, feedback
            }
        };
        var flyout = new Flyout { Content = content, Placement = PlacementMode.BottomEdgeAlignedRight };
        trigger.Flyout = flyout;

        MainWindowViewModel? subscribed = null;
        MainWindowViewModel? opener = null;
        MainWindowViewModel.InspectorPullRequestSavedViewMenu? lease = null;
        Window? window = null;
        string? thread = null;
        long visit = 0;

        bool Mounted(MainWindowViewModel owner) =>
            ReferenceEquals(DataContext, owner) && this.IsAttachedToVisualTree() &&
            trigger.IsEffectivelyVisible && trigger.IsEffectivelyEnabled && owner.CanUseInspectorPullRequestSavedViews &&
            TopLevel.GetTopLevel(trigger) is Window { IsVisible: true };
        bool StillOwnsPopup() =>
            flyout.IsOpen && opener is { } owner && Mounted(owner) &&
            ReferenceEquals(TopLevel.GetTopLevel(trigger), window) &&
            owner.ActiveThread?.ThreadId == thread && owner.ComposerDraftVisit == visit &&
            (lease is null || owner.OwnsInspectorPullRequestSavedViewMenu(lease));

        void SetFeedback(string value)
        {
            feedback.Text = value;
            feedback.IsVisible = value.Length != 0;
        }

        void UpdateSave()
        {
            var count = lease?.Presets.Count ?? 16;
            field.IsEnabled = count < 16;
            save.IsEnabled = field.IsEnabled && !string.IsNullOrWhiteSpace(field.Text);
        }

        void FillChoices()
        {
            choices.Children.Clear();
            if (lease is not { } snapshot || opener is not { } owner) return;
            foreach (var view in snapshot.Presets.Take(16))
            {
                var caption = new TextBlock { Text = view.Name, TextTrimming = TextTrimming.CharacterEllipsis };
                var option = new Button
                {
                    Content = caption, Tag = view, Classes = { "ghost", "row", "pr-saved-view-option" },
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left
                };
                AutomationProperties.SetName(option, view.Name);
                choices.Children.Add(option);
                option.Click += (_, _) =>
                {
                    if (!StillOwnsPopup() || !ReferenceEquals(lease, snapshot) ||
                        !ReferenceEquals(TopLevel.GetTopLevel(option), TopLevel.GetTopLevel(content)) ||
                        !owner.TryApplyInspectorPullRequestView(snapshot, view))
                    {
                        SetFeedback(UiText.T("无法应用保存的视图，请重新打开此菜单。"));
                        return;
                    }
                    flyout.Hide();
                };
            }
            empty.IsVisible = choices.Children.Count == 0;
            UpdateSave();
        }

        void RefreshTrigger()
        {
            trigger.IsVisible = subscribed?.CanUseInspectorPullRequestSavedViews == true;
            if (flyout.IsOpen && opener is not null && !StillOwnsPopup()) flyout.Hide();
        }

        void UpdateWorkspace()
        {
            var next = this.IsAttachedToVisualTree() ? DataContext as MainWindowViewModel : null;
            if (!ReferenceEquals(subscribed, next))
            {
                if (flyout.IsOpen) flyout.Hide();
                if (subscribed is not null) subscribed.PropertyChanged -= OwnerChanged;
                subscribed = next;
                if (subscribed is not null) subscribed.PropertyChanged += OwnerChanged;
            }
            RefreshTrigger();
        }

        void OwnerChanged(object? sender, PropertyChangedEventArgs args) => RefreshTrigger();
        DataContextChanged += (_, _) => UpdateWorkspace();
        AttachedToVisualTree += (_, _) => UpdateWorkspace();
        DetachedFromVisualTree += (_, _) =>
        {
            if (flyout.IsOpen) flyout.Hide();
            if (subscribed is not null) subscribed.PropertyChanged -= OwnerChanged;
            subscribed = null;
            trigger.IsVisible = false;
        };

        flyout.Opened += (_, _) =>
        {
            if (subscribed is not { } owner || !Mounted(owner)) { flyout.Hide(); return; }
            opener = owner;
            thread = owner.ActiveThread?.ThreadId;
            visit = owner.ComposerDraftVisit;
            window = TopLevel.GetTopLevel(trigger) as Window;
            lease = owner.CaptureInspectorPullRequestSavedViewMenu();
            field.Text = "";
            SetFeedback(lease is null ? UiText.T("无法读取保存的视图。") :
                lease.Presets.Count >= 16 ? UiText.T("已达到 16 个保存视图的上限。") : "");
            UpdateSave();
            FillChoices();
            if (field.IsEnabled) field.Focus(NavigationMethod.Tab);
            else if (choices.Children.OfType<Button>().FirstOrDefault() is { } first) first.Focus(NavigationMethod.Tab);
        };
        flyout.Closed += (_, _) =>
        {
            lease = null;
            opener = null;
            window = null;
            thread = null;
            choices.Children.Clear();
            empty.IsVisible = false;
            field.Text = "";
            SetFeedback("");
        };
        field.TextChanged += (_, _) => UpdateSave();
        save.Click += (_, _) =>
        {
            if (!StillOwnsPopup() || opener is not { } owner || lease is not { } snapshot ||
                !ReferenceEquals(TopLevel.GetTopLevel(save), TopLevel.GetTopLevel(content)) ||
                !owner.TrySaveInspectorPullRequestView(snapshot, field.Text ?? ""))
            {
                SetFeedback(UiText.T("无法保存视图，请检查名称或重新打开此菜单。"));
                return;
            }
            flyout.Hide();
        };
    }
}
