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
        var manage = NamedSavedPrViewButton("ManagePrSavedViewsButton", "管理保存的视图");
        var renameField = new TextBox
        {
            Name = "PrSavedViewRenameName", Classes = { "compact" }, MaxLength = 64,
            PlaceholderText = UiText.T("新视图名称")
        };
        AutomationProperties.SetName(renameField, UiText.T("新视图名称"));
        var editTitle = new TextBlock { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var confirmRename = NamedSavedPrViewButton("ConfirmPrSavedViewRenameButton", "确认重命名");
        var confirmRemove = NamedSavedPrViewButton("ConfirmPrSavedViewRemoveButton", "确认移除");
        var cancelEdit = NamedSavedPrViewButton("CancelPrSavedViewEditButton", "取消");
        var editor = new StackPanel
        {
            Spacing = 4, IsVisible = false,
            Children = { editTitle, renameField, new WrapPanel { Children = { confirmRename, confirmRemove, cancelEdit } } }
        };
        var feedback = new TextBlock { Name = "PrSavedViewFeedback", IsVisible = false, Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        var content = new StackPanel
        {
            Width = 230, Spacing = 6,
            Children =
            {
                title,
                new ScrollViewer { Content = choices, MaxHeight = 160, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto },
                empty, manage, field, save, editor, feedback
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
        bool managing = false;
        MainWindowViewModel.PullRequestSavedView? editTarget = null;
        MainWindowViewModel.InspectorPullRequestSavedViewMenu? editLease = null;
        bool removing = false;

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

        bool PopupContains(Control control) =>
            TopLevel.GetTopLevel(content) is { } popupRoot && ReferenceEquals(TopLevel.GetTopLevel(control), popupRoot) &&
            content.IsVisualAncestorOf(control) && control.IsEffectivelyVisible && control.IsEffectivelyEnabled;

        void ClearEdit()
        {
            editTarget = null;
            editLease = null;
            removing = false;
            editor.IsVisible = false;
            renameField.Text = "";
        }

        void BeginEdit(Button button, MainWindowViewModel.InspectorPullRequestSavedViewMenu snapshot,
            MainWindowViewModel.PullRequestSavedView view, bool remove)
        {
            if (!managing || !StillOwnsPopup() || !PopupContains(button) || !ReferenceEquals(lease, snapshot)) return;
            SetFeedback("");
            editTarget = view;
            editLease = snapshot;
            removing = remove;
            editTitle.Text = string.Format(UiText.T(remove ? "移除视图“{0}”？" : "重命名视图“{0}”"), view.Name);
            renameField.IsVisible = confirmRename.IsVisible = !remove;
            confirmRemove.IsVisible = remove;
            renameField.Text = remove ? "" : view.Name;
            editor.IsVisible = true;
            if (remove) cancelEdit.Focus(NavigationMethod.Tab);
            else
            {
                renameField.Focus(NavigationMethod.Tab);
                renameField.SelectAll();
            }
        }

        void ConfirmEdit(Button button, bool remove)
        {
            if (!managing || !StillOwnsPopup() || !PopupContains(button) || !editor.IsVisible || removing != remove ||
                editTarget is not { } target || editLease is not { } snapshot ||
                !ReferenceEquals(lease, snapshot) || opener is not { } owner) return;
            var name = renameField.Text?.Trim() ?? "";
            if (!remove && (name.Length == 0 || snapshot.Presets.Any(view => !ReferenceEquals(view, target) &&
                    string.Equals(view.Name, name, StringComparison.OrdinalIgnoreCase))))
            {
                SetFeedback(UiText.T(name.Length == 0 ? "请输入视图名称。" : "已有同名视图。"));
                return;
            }
            if (!(remove ? owner.TryDeleteInspectorPullRequestView(snapshot, target) :
                    owner.TryRenameInspectorPullRequestView(snapshot, target, name)))
            {
                SetFeedback(UiText.T("无法更改保存的视图，请重新打开此菜单。"));
                return;
            }

            ClearEdit();
            lease = owner.CaptureInspectorPullRequestSavedViewMenu();
            if (lease is null) { flyout.Hide(); return; }
            SetFeedback("");
            FillChoices();
            if (manage.IsVisible) manage.Focus(NavigationMethod.Tab);
            else field.Focus(NavigationMethod.Tab);
        }

        void UpdateSelectedView(Button button, MainWindowViewModel.InspectorPullRequestSavedViewMenu snapshot,
            MainWindowViewModel.PullRequestSavedView view)
        {
            if (!managing || editor.IsVisible || !StillOwnsPopup() || !PopupContains(button) ||
                !ReferenceEquals(lease, snapshot) || opener is not { } owner) return;
            if (!owner.TryUpdateInspectorPullRequestView(snapshot, view))
            {
                SetFeedback(UiText.T("无法更改保存的视图，请重新打开此菜单。"));
                return;
            }

            lease = owner.CaptureInspectorPullRequestSavedViewMenu();
            if (lease is null) { flyout.Hide(); return; }
            SetFeedback("");
            FillChoices();
            manage.Focus(NavigationMethod.Tab);
        }

        void FillChoices()
        {
            choices.Children.Clear();
            if (lease is not { } snapshot || opener is not { } owner)
            {
                manage.IsVisible = false;
                return;
            }
            if (snapshot.Presets.Count == 0) managing = false;
            manage.IsVisible = snapshot.Presets.Count > 0;
            var manageLabel = UiText.T(managing ? "完成管理" : "管理保存的视图");
            manage.Content = manageLabel;
            AutomationProperties.SetName(manage, manageLabel);
            field.IsVisible = save.IsVisible = !managing;
            foreach (var view in snapshot.Presets.Take(16))
            {
                if (managing)
                {
                    var label = new TextBlock { Text = view.Name, TextTrimming = TextTrimming.CharacterEllipsis };
                    var update = NamedSavedPrViewButton("UpdatePrSavedViewButton", "更新保存的视图");
                    update.Classes.Add("pr-saved-view-update");
                    update.Tag = view;
                    update.IsEnabled = view.Query != snapshot.Query ||
                        view.OnlyPassingOrUnknownChecks != snapshot.OnlyPassingOrUnknownChecks;
                    AutomationProperties.SetName(update, string.Format(UiText.T("更新视图“{0}”"), view.Name));
                    update.Click += (_, _) => UpdateSelectedView(update, snapshot, view);
                    var rename = NamedSavedPrViewButton("RenamePrSavedViewButton", "重命名");
                    var remove = NamedSavedPrViewButton("RemovePrSavedViewButton", "移除");
                    rename.Classes.Add("pr-saved-view-rename");
                    remove.Classes.Add("pr-saved-view-remove");
                    rename.Tag = remove.Tag = view;
                    AutomationProperties.SetName(rename, string.Format(UiText.T("重命名视图“{0}”"), view.Name));
                    AutomationProperties.SetName(remove, string.Format(UiText.T("移除视图“{0}”"), view.Name));
                    rename.Click += (_, _) => BeginEdit(rename, snapshot, view, remove: false);
                    remove.Click += (_, _) => BeginEdit(remove, snapshot, view, remove: true);
                    choices.Children.Add(new StackPanel
                    {
                        Spacing = 2,
                        Children = { label, new WrapPanel { Children = { update, rename, remove } } }
                    });
                    continue;
                }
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
            managing = false;
            ClearEdit();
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
            managing = false;
            ClearEdit();
            field.Text = "";
            SetFeedback("");
        };
        field.TextChanged += (_, _) => UpdateSave();
        manage.Click += (_, _) =>
        {
            if (!StillOwnsPopup() || !PopupContains(manage) || lease?.Presets.Count is not > 0) return;
            managing = !managing;
            ClearEdit();
            SetFeedback("");
            FillChoices();
            if (managing && choices.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Classes.Contains("pr-saved-view-rename")) is { } first)
                first.Focus(NavigationMethod.Tab);
        };
        confirmRename.Click += (_, _) => ConfirmEdit(confirmRename, remove: false);
        confirmRemove.Click += (_, _) => ConfirmEdit(confirmRemove, remove: true);
        cancelEdit.Click += (_, _) =>
        {
            if (!StillOwnsPopup() || !PopupContains(cancelEdit)) return;
            ClearEdit();
            SetFeedback("");
            manage.Focus(NavigationMethod.Tab);
        };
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

    private static Button NamedSavedPrViewButton(string name, string label)
    {
        var text = UiText.T(label);
        var button = new Button { Name = name, Classes = { "ghost" }, Content = text };
        AutomationProperties.SetName(button, text);
        return button;
    }
}
