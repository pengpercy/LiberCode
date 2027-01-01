using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using System.Collections.Specialized;
using System.ComponentModel;
using LiberCode.Helpers;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class SettingsWindow : Window
{
    private SettingsViewModel? _settings;
    private ScheduledTasksPageViewModel? _scheduledEditor;
    private Flyout? _scopeMenu;
    private Control? _returnFocus;
    private Button? _resetInvoker;
    private Grid? _activeSheet;

    public SettingsWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, HandleSettingsKeyboard, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => CancelPickerShortcutRecording();
        Activated += (_, _) => _settings?.RefreshAutoSettlePolicy();
        MainWindow.ApplyDesktopChrome(this, titleBarHeight: 46);
        SmallAppIcon.IsVisible = !DesktopWindowChrome.ButtonsOnLeft;
        DesktopWindowChrome.AttachCaptionSpace(this, LeftCaptionSpace, RightCaptionSpace);
        DataContextChanged += (_, _) =>
        {
            CloseProjectIconOverlay();
            _resetInvoker = null;
            _settings?.CancelPickerShortcutFilePreview();
            _settings?.DetachLocalUsageView(this);
            _settings?.DevicePairing.Leave();
            UnsubscribeSettings();
            SettingsSelectionSlide.ResetSelectionLayout();
            _settings = DataContext as SettingsViewModel;
            MainWindow.ApplyInterfaceFont(this, _settings);
            if (_settings is not null)
            {
                _settings.NavigateRequested += ShowSelectedPage;
                _settings.VisibleGroups.CollectionChanged += OnVisibleGroupsChanged;
                _settings.PropertyChanged += OnSettingsChanged;
                _settings.RejectedHideAllSettledToolsEdit += ReconcileRejectedHideAllSettledToggle;
                _scheduledEditor = _settings.ScheduledTasks;
                if (_scheduledEditor is not null) _scheduledEditor.PropertyChanged += OnScheduledEditorChanged;
                if (IsVisible) _settings.AttachLocalUsageView(this);
            }
        };
        Opened += (_, _) =>
        {
            _settings?.AttachLocalUsageView(this);
            _settings?.RefreshAutoSettlePolicy();
            if (_settings?.SelectedPage is { } page)
                ShowSelectedPage(page);
            var setupOwner = _settings;
            var setupTarget = setupOwner?.TakeLocalProviderSetupList();
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsVisible) return;
                if (setupTarget is null) { SettingsSearch.Focus(); return; }
                // A requested focus is one-shot. If another route, page or
                // row won during window opening, do not focus anything newer.
                if (setupOwner is null || !ReferenceEquals(_settings, setupOwner) || !setupOwner.OwnsLocalProviderSetupList(setupTarget) ||
                    SettingsDetail.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("providerRow") &&
                        ReferenceEquals(button.DataContext, setupTarget.Row) && button.IsEffectivelyVisible && button.IsEffectivelyEnabled)
                        .Take(2).ToArray() is not [var row]) return;
                row.BringIntoView();
                if (IsVisible && ReferenceEquals(_settings, setupOwner) && setupOwner.OwnsLocalProviderSetupList(setupTarget) &&
                    row.IsAttachedToVisualTree() && ReferenceEquals(TopLevel.GetTopLevel(row), this) && SettingsDetail.IsVisualAncestorOf(row) &&
                    row.IsEffectivelyVisible && row.IsEffectivelyEnabled && ReferenceEquals(row.DataContext, setupTarget.Row)) row.Focus();
            }, DispatcherPriority.Input);
        };
        Closed += (_, _) =>
        {
            CloseProjectIconOverlay();
            if (_settings is not null)
            {
                _settings.CancelPickerShortcutFilePreview();
                _settings.DetachLocalUsageView(this);
                _settings.ResetAccountUsage();
                _settings.DevicePairing.Leave();
                _scheduledEditor?.CancelCommand.Execute(null);
                UnsubscribeSettings();
                _settings.CloseOverlaysCommand.Execute(null);
            }
        };
    }

    private void TitleBarPointerPressed(object? sender, PointerPressedEventArgs args) => MainWindow.MoveTitleBar(this, args);

    private async void ConfirmRemoveProvider(object? sender, RoutedEventArgs args)
    {
        if (_settings is not { } settings || !IsVisible) return;
        var review = await settings.ReviewProviderRemovalAsync(instance =>
        {
            var provider = instance.DisplayName + " (" + instance.InstanceId + ")";
            if (instance.Configuration?.RemoteHost is { Length: > 0 } host)
                provider += " · " + host;
            var detail = provider + "\n\n" + UiText.T("这会移除该实例的配置和此应用保存的凭据。");
            return PreviewDialog.ConfirmAsync(this, "移除提供方实例？", "移除实例", detail, defaultAccept: false);
        });
        if (review is not null && IsVisible && ReferenceEquals(settings, _settings))
            settings.RemoveReviewedProvider(review);
    }

    private async void BrowseProviderExecutable(object? sender, RoutedEventArgs args)
    {
        var settings = _settings;
        if (settings is null || !StorageProvider.CanOpen) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = UiText.T("选择可执行文件"), AllowMultiple = false
        });
        if (settings.IsProviderInstanceOpen && files.FirstOrDefault()?.TryGetLocalPath() is { } path)
            settings.ProviderPath = path;
    }

    // Tests replace only the OS picker. File validation, confirmation and SQLite
    // persistence go through the same path as a native selection.
    internal Func<Task<string?>>? SelectPickerShortcutPathOverride { get; set; }

    private async void BrowsePickerShortcutFile(object? sender, RoutedEventArgs args)
    {
        if (_settings is not { } settings) return;
        var select = SelectPickerShortcutPathOverride;
        if (select is null && !StorageProvider.CanOpen) return;
        await settings.PreviewPickerShortcutFileAsync(async token =>
        {
            var path = await (select ?? SelectPickerShortcutPathAsync)();
            if (path is null || token.IsCancellationRequested || !IsVisible || _settings != settings) return null;
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Device | FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Expected a regular file.");
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                var stat = new System.Diagnostics.ProcessStartInfo("/usr/bin/stat");
                stat.Environment["LC_ALL"] = "C";
                foreach (var part in OperatingSystem.IsMacOS() ? new[] { "-f", "%HT", path } : ["-c", "%F", "--", path])
                    stat.ArgumentList.Add(part);
                var result = await LiberCode.Core.Projects.ProjectMachine.RunProcessAsync(stat, null, timeout.Token);
                if (result.ExitCode != 0 || result.StdOut.TrimEnd('\r', '\n') is not ("regular file" or "Regular File"))
                    throw new IOException("Expected a regular file.");
            }
            token.ThrowIfCancellationRequested();
            if (!IsVisible || _settings != settings) return null;
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        });
    }

    private async Task<string?> SelectPickerShortcutPathAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = UiText.T("选择快捷键 JSON 文件"),
            AllowMultiple = false,
            FileTypeFilter = [new("JSON") { Patterns = ["*.json"] }]
        });
        using var selected = files.FirstOrDefault();
        return selected is null ? null : selected.TryGetLocalPath() ?? throw new IOException("Expected a local file.");
    }

    private void SelectAnchor(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: SettingsPage page })
            _settings?.SelectPage(page);
    }

    private void ChooseProjectIcon(object? sender, RoutedEventArgs args)
    {
        if (ProjectIconOverlay.IsVisible || _settings is not { SelectedProject: { } project } settings)
            return;
        var picker = new ProjectIconPicker(project, icon =>
        {
            CloseProjectIconOverlay();
            if (icon is not null && ReferenceEquals(_settings, settings))
                settings.ApplyProjectIcon(project, icon);
        });
        picker.Loaded += (_, _) => picker.FocusInitialControl();
        ShowProjectIconOverlay(picker);
    }

    private void ChooseProjectIconFile(object? sender, RoutedEventArgs args)
    {
        if (ProjectIconOverlay.IsVisible || _settings is not { SelectedProject: { IsRemote: false } project } settings)
            return;
        ProjectFaviconPicker? picker = null;
        picker = new ProjectFaviconPicker(project, StorageProvider.CanOpen &&
            (!OperatingSystem.IsWindows() || Path.IsPathFullyQualified(project.Location)), () => BrowseProjectIconAsync(project), icon =>
        {
            if (ReferenceEquals(ProjectIconDialog.Content, picker) && ReferenceEquals(_settings, settings))
            {
                CloseProjectIconOverlay();
                if (!settings.ApplyProjectIcon(project, icon))
                    icon.Image?.Dispose();
            }
            else
                icon.Image?.Dispose();
        });
        picker.Loaded += async (_, _) => await picker.OpenAsync();
        ShowProjectIconOverlay(picker);
    }

    private async Task<string?> BrowseProjectIconAsync(ProjectOption project)
    {
        using var start = Path.IsPathFullyQualified(project.Location) && Directory.Exists(project.Location)
            ? await StorageProvider.TryGetFolderFromPathAsync(project.Location) : null;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = UiText.T("选择项目图标文件"), AllowMultiple = false, SuggestedStartLocation = start,
            FileTypeFilter = [new FilePickerFileType(UiText.T("图像文件"))
            {
                Patterns = ProjectFavicon.Extensions.Select(extension => "*" + extension).ToArray()
            }]
        });
        using var file = files.FirstOrDefault();
        if (file is null) return null;
        return file.TryGetLocalPath() ?? throw new IOException();
    }

    private void ShowProjectIconOverlay(Control picker)
    {
        ProjectIconDialog.Content = picker;
        ProjectIconOverlay.IsVisible = true;
        UpdateSheetFocus();
    }

    private void CloseProjectIconOverlay()
    {
        if (!ProjectIconOverlay.IsVisible)
            return;
        ProjectIconOverlay.IsVisible = false;
        ProjectIconDialog.Content = null;
        UpdateSheetFocus();
    }

    private sealed record FontChoices(Flyout Menu, TextBox Search, ListBox List, TextBlock Empty, string[] Families)
    {
        public string? RenderedSearch { get; set; }
    }
    private FontChoices? _fontChoices;

    private void OpenInterfaceFontChoices(object? sender, EventArgs args)
    {
        if (sender is not Flyout { Content: StackPanel panel } menu) return;
        var choices = new FontChoices(menu, panel.Children.OfType<TextBox>().Single(),
            panel.Children.OfType<ListBox>().Single(), panel.Children.OfType<TextBlock>().Single(),
            SettingsViewModel.InstalledInterfaceFonts());
        _fontChoices = choices;
        choices.Search.Text = "";
        UpdateFontChoices(choices);
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(choices, _fontChoices) && menu.IsOpen) choices.Search.Focus();
        }, DispatcherPriority.Input);
    }

    private void CloseInterfaceFontChoices(object? sender, EventArgs args)
    {
        if (_fontChoices is not { } choices || !ReferenceEquals(sender, choices.Menu)) return;
        _fontChoices = null;
        choices.List.ItemsSource = null;
    }

    private void FilterInterfaceFontChoices(object? sender, TextChangedEventArgs args)
    {
        if (_fontChoices is { } choices && ReferenceEquals(sender, choices.Search))
            UpdateFontChoices(choices);
    }

    private static void UpdateFontChoices(FontChoices choices)
    {
        // Search never edits InterfaceFontDraft. Only explicitly choosing a row can save it.
        choices.RenderedSearch = choices.Search.Text;
        var query = choices.RenderedSearch?.Trim() ?? "";
        var matches = query.Length == 0 ? choices.Families :
            choices.Families.Where(name => name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        choices.List.ItemsSource = matches;
        choices.List.SelectedIndex = -1;
        choices.List.IsVisible = matches.Length != 0;
        choices.Empty.IsVisible = matches.Length == 0;
        if (matches.Length > 0) choices.List.ScrollIntoView(0);
    }

    private void InterfaceFontSearchKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key is not (Key.Up or Key.Down or Key.Enter) || args.KeyModifiers != KeyModifiers.None ||
            _fontChoices is not { Menu.IsOpen: true } choices || !ReferenceEquals(sender, choices.Search) ||
            !choices.Search.IsFocused || EditingInterfaceFont(choices.Search)) return;
        // A text change invalidates selection even if a pending TextChanged
        // notification has not yet refreshed the rows.
        if (choices.RenderedSearch != choices.Search.Text) UpdateFontChoices(choices);
        if (args.Key is Key.Up or Key.Down)
        {
            var count = choices.List.ItemCount;
            if (count == 0) return;
            var current = choices.List.SelectedIndex;
            var next = current < 0 ? (args.Key == Key.Up ? count - 1 : 0) :
                Math.Clamp(current + (args.Key == Key.Up ? -1 : 1), 0, count - 1);
            choices.List.SelectedIndex = next;
            choices.List.ScrollIntoView(next);
            args.Handled = true;
            return;
        }

        args.Handled = true;
        if (choices.List.SelectedItem is string selected)
        {
            ApplyFontChoice(choices, selected);
            return;
        }
        // Retain the prior direct Enter action for nonempty queries with
        // one remaining result or an exact installed family name.
        var query = choices.Search.Text?.Trim();
        if (string.IsNullOrEmpty(query)) return;
        var matches = choices.List.Items.Cast<string>();
        var match = choices.List.ItemCount == 1 ? matches.Single() :
            matches.FirstOrDefault(name => string.Equals(name, query, StringComparison.OrdinalIgnoreCase));
        if (match is not null) ApplyFontChoice(choices, match);
    }

    private void ChooseInterfaceFont(object? sender, RoutedEventArgs args)
    {
        if (_fontChoices is { } choices && sender is Button { Content: string family } row &&
            row.GetVisualAncestors().Contains(choices.List)) ApplyFontChoice(choices, family);
    }

    private void ApplyFontChoice(FontChoices choices, string family)
    {
        if (!ReferenceEquals(_fontChoices, choices) || !IsVisible || !choices.Menu.IsOpen ||
            choices.RenderedSearch != choices.Search.Text || choices.Menu.Target is not
            Button { IsEffectivelyVisible: true, DataContext: SettingsViewModel settings } ||
            !ReferenceEquals(_settings, settings) || !choices.List.Items.Cast<string>().Contains(family)) return;
        CancelInterfaceFontCommit();
        choices.Menu.Hide();
        if (!IsVisible || !ReferenceEquals(_settings, settings)) return;
        settings.InterfaceFontDraft = family;
        settings.CommitInterfaceFont(finishEditing: true);
    }

    private IDisposable? _interfaceFontCommit;

    private void CancelInterfaceFontCommit()
    {
        _interfaceFontCommit?.Dispose();
        _interfaceFontCommit = null;
    }

    private static bool EditingInterfaceFont(TextBox input) =>
        input.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 });

    private void InterfaceFontChanged(object? sender, TextChangedEventArgs args)
    {
        if (sender is not TextBox { IsFocused: true, IsEffectivelyVisible: true, DataContext: SettingsViewModel settings } input ||
            !ReferenceEquals(settings, _settings)) return;
        CancelInterfaceFontCommit();
        var draft = input.Text;
        _interfaceFontCommit = DispatcherTimer.RunOnce(() =>
        {
            _interfaceFontCommit = null;
            if (IsVisible && input.IsFocused && input.IsEffectivelyVisible && ReferenceEquals(_settings, settings) &&
                ReferenceEquals(input.DataContext, settings) && settings.InterfaceFontDraft == draft && !EditingInterfaceFont(input))
                settings.CommitInterfaceFont(finishEditing: false);
        }, TimeSpan.FromMilliseconds(350));
    }

    private void InterfaceFontKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.KeyModifiers != KeyModifiers.None || sender is not TextBox box || EditingInterfaceFont(box)) return;
        if (args.Key == Key.Escape)
        {
            // Leave the text and focus alone. Only Enter or a later blur can
            // finish this edit; a pending debounce must not fire after Escape.
            CancelInterfaceFontCommit();
            return;
        }
        if (args.Key != Key.Enter) return;
        FinishInterfaceFontEdit(sender, args);
        args.Handled = true;
    }

    private void FinishInterfaceFontEdit(object? sender, RoutedEventArgs args)
    {
        CancelInterfaceFontCommit();
        if (sender is TextBox { DataContext: SettingsViewModel settings } input &&
            ReferenceEquals(_settings, settings) && !EditingInterfaceFont(input))
            settings.CommitInterfaceFont(finishEditing: true);
    }

    private void UnsubscribeSettings()
    {
        CancelAutoSettleDaysEditor();
        _settings?.EndLinuxMicrophoneRefresh();
        _fontChoices?.Menu.Hide();
        CancelInterfaceFontCommit();
        if (_settings is null)
            return;
        _settings.NavigateRequested -= ShowSelectedPage;
        _settings.VisibleGroups.CollectionChanged -= OnVisibleGroupsChanged;
        _settings.PropertyChanged -= OnSettingsChanged;
        _settings.RejectedHideAllSettledToolsEdit -= ReconcileRejectedHideAllSettledToggle;
        if (_scheduledEditor is not null) _scheduledEditor.PropertyChanged -= OnScheduledEditorChanged;
        _scheduledEditor = null;
    }

    private void OnVisibleGroupsChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.Action == NotifyCollectionChangedAction.Reset)
            SettingsSelectionSlide.ResetSelectionLayout();
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SettingsViewModel.InterfaceFontOverride))
            MainWindow.ApplyInterfaceFont(this, _settings);
        if (args.PropertyName is nameof(SettingsViewModel.IsAddProviderOpen) or nameof(SettingsViewModel.IsProviderInstanceOpen)
            or nameof(SettingsViewModel.IsAddEnvironmentOpen) or nameof(SettingsViewModel.IsResetConfirmOpen))
            Dispatcher.UIThread.Post(UpdateSheetFocus, DispatcherPriority.Loaded);
    }

    private void OnScheduledEditorChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ScheduledTasksPageViewModel.EditorOpen))
            Dispatcher.UIThread.Post(UpdateSheetFocus, DispatcherPriority.Loaded);
    }

    private void DismissScheduledEditor(object? sender, PointerPressedEventArgs args)
    {
        if (!ReferenceEquals(args.Source, sender)) return;
        _scheduledEditor?.CancelCommand.Execute(null);
        args.Handled = true;
    }

    private void UpdateSheetFocus()
    {
        if (!IsVisible)
            return;
        var previous = _activeSheet;
        _activeSheet = ProjectIconOverlay.IsVisible ? ProjectIconOverlay
            : _settings?.IsResetConfirmOpen == true ? ResetOverlay
            : _settings?.IsAddEnvironmentOpen == true ? EnvironmentOverlay
            : _settings?.IsProviderInstanceOpen == true ? ProviderInstanceOverlay
            : _scheduledEditor?.EditorOpen == true ? ScheduledEditorOverlay
            : _settings?.IsAddProviderOpen == true ? ProviderCatalogOverlay
            : null;
        if (previous == _activeSheet)
            return;

        if (previous is null)
        {
            _returnFocus = _activeSheet == ResetOverlay && _resetInvoker is not null
                ? _resetInvoker : FocusManager?.GetFocusedElement() as Control;
            _resetInvoker = null;
        }
        SettingsToolbar.IsEnabled = SettingsSidebar.IsEnabled = SettingsBody.IsEnabled = _activeSheet is null;
        if (_activeSheet is null)
        {
            if (!TryFocusReturnTarget(_returnFocus) && !TryFocusReturnTarget(SettingsDetail))
                TryFocusReturnTarget(SettingsSearch);
            _returnFocus = null;
            return;
        }

        // The project pickers choose their own initial control on load.
        if (_activeSheet == ProjectIconOverlay)
            return;

        if (_activeSheet == ScheduledEditorOverlay)
            ScheduledEditorScroll.Offset = default;
        var initial = _activeSheet == ScheduledEditorOverlay ? ScheduledTaskName
            : _activeSheet == ResetOverlay ? ResetCancelButton
            : _activeSheet == EnvironmentOverlay ? EnvironmentHostInput
            : _activeSheet == ProviderInstanceOverlay ? ProviderNameInput
            : (Control?)_activeSheet.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Classes.Contains("providerChoice") && button.IsEffectivelyVisible);
        if (initial?.Focus() != true)
            _activeSheet.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.IsEffectivelyVisible)?.Focus();
    }

    private bool TryFocusReturnTarget(Control? target) =>
        target is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
        ReferenceEquals(TopLevel.GetTopLevel(target), this) && target.Focus();

    private void RequestResetFromButton(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SettingsPage page } button ||
            _settings is not { } settings || !ReferenceEquals(settings.SelectedPage, page) || HasSettingsOverlay)
            return;

        _resetInvoker = button;
        settings.RequestResetCommand.Execute(page);
        if (!settings.IsResetConfirmOpen)
            _resetInvoker = null;
    }

    private void DismissProjectIconOverlay(object? sender, PointerPressedEventArgs args)
    {
        if (!ReferenceEquals(args.Source, sender)) return;
        CloseProjectIconOverlay();
        args.Handled = true;
    }

    private void ResetProjectIcon(object? sender, RoutedEventArgs args)
    {
        if (_settings is { SelectedProject: { } project } settings)
            settings.ApplyProjectIcon(project, null);
    }

    private void ShowSelectedPage(SettingsPage page)
    {
        if (!page.IsChatSection) _settings?.EndLinuxMicrophoneRefresh();
        if (page.IsProviderSection) _settings?.DevicePairing.EnterGuestPolicy();
        SettingsScroll.Offset = default;
        SettingsSelectionSlide.InvalidateArrange();
        Dispatcher.UIThread.Post(() =>
        {
            if (_settings?.SelectedPage != page)
                return;

            var sidebarItem = SettingsNavigation.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(button => button.Classes.Contains("navRow") && ReferenceEquals(button.DataContext, page));
            sidebarItem?.BringIntoView();
            var match = SettingsDetail.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(border => border.Classes.Contains("settingRow") &&
                    border.DataContext is SettingRowViewModel { IsSearchMatch: true });
            match?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private async void RefreshLinuxMicrophoneDevices(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: SettingsViewModel settings } &&
            IsVisible && ReferenceEquals(_settings, settings) && settings.SelectedPage?.IsChatSection == true)
            await settings.RefreshLinuxMicrophonesAsync();
    }

    private void CommitLinuxMicrophoneDevice(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SettingsViewModel settings } button ||
            !IsVisible || !ReferenceEquals(_settings, settings) || settings.SelectedPage?.IsChatSection != true)
            return;
        var picker = button.FindAncestorOfType<Border>()?.GetVisualDescendants().OfType<ComboBox>()
            .SingleOrDefault(candidate => candidate.Name == "LinuxMicrophonePicker" && candidate.IsEffectivelyVisible);
        if (picker?.SelectedItem is LiberCode.Core.Composer.LinuxMicrophoneOption option)
            settings.ApplyLinuxMicrophone(option);
    }

    private void ClearSearch(object? sender, RoutedEventArgs args)
    {
        if (_settings is not null)
            _settings.Search = "";
        SettingsSearch.Focus();
    }

    private void OpenScopeMenu(object? sender, EventArgs args) => _scopeMenu = sender as Flyout;

    private Flyout? _sidebarNavigationMenu;
    private void OpenSidebarNavigationMenu(object? sender, EventArgs args) => _sidebarNavigationMenu = sender as Flyout;
    private void CloseSidebarNavigationMenu(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, _sidebarNavigationMenu)) _sidebarNavigationMenu = null;
    }

    private void PrepareDropdownFlyout(object? sender, EventArgs args)
    {
        if (sender is not PopupFlyoutBase flyout) return;
        // Keep the menu in the settings window alongside its anchor.
        if (flyout is Flyout { Content: Border { DataContext: SettingsViewModel settings } })
            settings.RefreshScopeMenu();
        flyout.Popup.ShouldUseOverlayLayer = true;
        DropdownMotion.SetAnimateOpen(flyout.Popup, true);
    }

    private void ChooseScope(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string scope } button)
        {
            if (button.DataContext is SettingsMenuOption { ScopeProjectOwner: not null } projectOption)
            {
                if (_settings is not { } settings || projectOption.Value != scope || !settings.CanSelectProjectScope(projectOption) ||
                    _scopeMenu is not { IsOpen: true, Content: Control panel } menu ||
                    !button.IsEffectivelyEnabled || !button.IsEffectivelyVisible || !panel.IsVisualAncestorOf(button)) return;
                menu.Hide();
                if (IsVisible && ReferenceEquals(_settings, settings) && ReferenceEquals(DataContext, settings))
                    settings.SelectProjectScope(projectOption);
                return;
            }
            // A project button without its bound registration is stale.
            if (scope.StartsWith("Project:", StringComparison.Ordinal)) return;
            _scopeMenu?.Hide();
            _settings?.SelectScopeCommand.Execute(scope);
        }
    }

    private void ChooseScopeOption(object? sender, RoutedEventArgs args) => ChooseScope(sender, args);

    private void DismissOverlay(object? sender, PointerPressedEventArgs args)
    {
        if (ReferenceEquals(args.Source, sender))
        {
            _settings?.CloseOverlaysCommand.Execute(null);
            args.Handled = true;
        }
    }

    private static bool IsVoiceDictionaryEnter(TextBox input, KeyEventArgs args) =>
        ReferenceEquals(args.Source, input) && input.IsFocused && args.Key == Key.Enter &&
        args.KeyModifiers == KeyModifiers.None && !EditingInterfaceFont(input);

    private void CommitVoiceDictionaryTerm(object? sender, KeyEventArgs args)
    {
        if (sender is not TextBox input || !IsVoiceDictionaryEnter(input, args)) return;
        args.Handled = true;
        if (_settings?.AddVoiceWord(input.Text) == true) input.Text = "";
    }

    private void BeginVoiceDictionaryAlias(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { Parent: Grid parent } ||
            parent.Children.OfType<TextBox>().FirstOrDefault() is not { } input) return;
        input.IsVisible = true;
        input.Focus(NavigationMethod.Pointer);
    }

    private void CommitVoiceDictionaryAlias(object? sender, KeyEventArgs args)
    {
        if (sender is not TextBox { DataContext: LiberCode.Core.Composer.LocalDictationWord owner } input ||
            !IsVoiceDictionaryEnter(input, args)) return;
        args.Handled = true;
        if (_settings?.AddVoiceWord(input.Text, owner) == true)
            this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box =>
                box.Name == "VoiceDictionaryTermInput" && box.IsEffectivelyVisible)?.Focus();
    }

    private void RemoveVoiceDictionaryWord(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: LiberCode.Core.Composer.LocalDictationWord owner }) _settings?.DeleteVoiceWord(owner);
    }

    private Button? _recordingPickerShortcut;
    private object? _recordingPickerIdleContent;

    private void BeginPickerShortcutRecording(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SettingRowViewModel { CanRecordPickerShortcut: true } } button)
            return;
        BeginShortcutRecording(button);
    }

    private void BeginPaletteShortcutRecording(object? sender, RoutedEventArgs args)
    {
        if (sender is Button button) BeginShortcutRecording(button);
    }

    // Reconcile the existing native target only after the exact settings
    // owner reports a rejected edit; no Click or other input event required.
    private void ReconcileRejectedHideAllSettledToggle(SettingRowViewModel row)
    {
        if (_settings is not { } settings || !settings.RequiresRejectedHideAllSettledToggleReset(row))
            return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!OwnsRejectedRow()) return;
            var matches = this.GetVisualDescendants().OfType<ToggleSwitch>()
                .Where(MountedExactToggle).Take(2).ToArray();
            if (matches is not [var toggle]) return;

            // Force the existing compiled two-way binding to transfer its
            // committed OFF source rather than replacing the binding.
            Avalonia.Data.BindingOperations.GetBindingExpressionBase(toggle, ToggleButton.IsCheckedProperty)?.UpdateTarget();
            if (OwnsRejectedRow() && MountedExactToggle(toggle) && toggle.IsChecked == true)
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        }, DispatcherPriority.Loaded);

        bool OwnsRejectedRow() => IsVisible && ReferenceEquals(_settings, settings) &&
            ReferenceEquals(DataContext, settings) && settings.RequiresRejectedHideAllSettledToggleReset(row);
        bool MountedExactToggle(ToggleSwitch toggle) =>
            ReferenceEquals(toggle.DataContext, row) && toggle.IsAttachedToVisualTree() &&
            toggle.IsEffectivelyVisible && ReferenceEquals(TopLevel.GetTopLevel(toggle), this);
    }

    private void ResetPaletteShortcutClick(object? sender, RoutedEventArgs args) =>
        _settings?.ApplyPaletteShortcut(SettingsViewModel.DefaultPaletteBinding);

    private void ResetComposerActionShortcutClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: SettingRowViewModel row }) _settings?.ApplyComposerShortcut(row, "");
    }

    private void ResetNewConversationShortcutClick(object? sender, RoutedEventArgs args) =>
        _settings?.ApplyNewConversationShortcut(SettingsViewModel.DefaultNewConversationBinding);

    private void ResetThreadNavigationShortcutClick(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: SettingRowViewModel row })
            _settings?.ApplyThreadNavigationShortcut(row, "off");
    }

    private void BeginShortcutRecording(Button button)
    {
        if (ReferenceEquals(button, _recordingPickerShortcut))
        {
            CancelPickerShortcutRecording();
            return;
        }
        CancelPickerShortcutRecording();
        button.Focus();
        if (!button.IsFocused) return;
        _recordingPickerShortcut = button;
        _recordingPickerIdleContent = button.Content;
        button.SetCurrentValue(ContentControl.ContentProperty, UiText.T("请按快捷键"));
    }

    private void PickerShortcutRecorderLostFocus(object? sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, _recordingPickerShortcut)) CancelPickerShortcutRecording();
    }

    private void CancelPickerShortcutRecording()
    {
        if (_recordingPickerShortcut is not { } button) return;
        _recordingPickerShortcut = null;
        button.SetCurrentValue(ContentControl.ContentProperty, _recordingPickerIdleContent);
        _recordingPickerIdleContent = null;
    }

    private bool HandlePickerShortcutRecording(KeyEventArgs args)
    {
        if (_recordingPickerShortcut is not { IsFocused: true, DataContext: SettingRowViewModel row }) return false;
        args.Handled = true;
        if (args.Key == Key.Escape)
            CancelPickerShortcutRecording();
        else if (_settings is { } capture && capture.OwnsComposerCaptureShortcutRow(row))
        {
            if (SettingsViewModel.ReadRecordedComposerCaptureShortcut(args) is { } captureChord)
            {
                CancelPickerShortcutRecording();
                capture.ApplyComposerCaptureShortcut(captureChord);
            }
        }
        else if (_settings is { } settings && settings.OwnsComposerShortcutRow(row))
        {
            if (SettingsViewModel.ReadRecordedComposerShortcut(args) is { } composerChord)
            {
                CancelPickerShortcutRecording();
                settings.ApplyComposerShortcut(row, composerChord);
            }
        }
        else if (_settings is { } newConversation && ReferenceEquals(row, newConversation.NewConversationShortcutRow))
        {
            if (args.Key is not (Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or
                Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.ImeProcessed or Key.DeadCharProcessed))
            {
                CancelPickerShortcutRecording();
                newConversation.ApplyNewConversationShortcut(SettingsViewModel.ReadNewConversationShortcut(args));
            }
        }
        else if (_settings is { } navigation && navigation.OwnsThreadNavigationShortcutRow(row))
        {
            if (SettingsViewModel.ReadThreadNavigationShortcut(args) is { } navigationChord)
            {
                CancelPickerShortcutRecording();
                navigation.ApplyThreadNavigationShortcut(row, navigationChord);
            }
        }
        else if (SettingsViewModel.ReadRecordedPickerShortcut(args,
                     allowSpace: !ReferenceEquals(row, _settings?.PaletteShortcutRow)) is { } chord)
        {
            CancelPickerShortcutRecording();
            if (ReferenceEquals(row, _settings?.PaletteShortcutRow)) _settings?.ApplyPaletteShortcut(chord);
            else _settings?.ApplyRecordedPickerShortcut(row, chord);
        }
        return true;
    }

    private void HandleSettingsKeyboard(object? sender, KeyEventArgs args)
    {
        if (HandlePickerShortcutRecording(args)) return;
        if (HandleAutoSettleDaysKeyboard(args)) return;
        if (_fontChoices is { Menu.IsOpen: true } choices)
        {
            if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None)
            {
                if (!EditingInterfaceFont(choices.Search)) choices.Menu.Hide();
                args.Handled = true;
            }
            return;
        }
        if (args.Key == Key.Escape && args.KeyModifiers == KeyModifiers.None &&
            _sidebarNavigationMenu is { IsOpen: true } navigation)
        {
            navigation.Hide();
            args.Handled = true;
            return;
        }
        if (ProjectIconOverlay.IsVisible)
        {
            if (args.Key == Key.Escape && !args.Handled)
            {
                CloseProjectIconOverlay();
                args.Handled = true;
            }
            return;
        }
        // The project recorder owns even reserved chords until Save, including Mod+F.
        if (ProjectSettingsView.OwnsShortcutKey(args) || SettingsSearchOwnsComposition(args.Key) || AutoSettleDaysOwnsComposition(args)) return;
        var modifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (args.KeyModifiers == modifier && args.Key == Key.F && !HasSettingsOverlay)
        {
            SettingsSearch.Focus();
            SettingsSearch.SelectAll();
            args.Handled = true;
        }
        else if (args.KeyModifiers == KeyModifiers.None && SettingsSearch.IsFocused && !HasSettingsOverlay &&
                 _settings is { } settings && !string.IsNullOrWhiteSpace(settings.Search))
        {
            switch (args.Key)
            {
                case Key.Up:
                case Key.Down:
                    settings.PreviewSearchResult(args.Key == Key.Up ? -1 : 1);
                    args.Handled = true;
                    break;
                case Key.Enter when settings.SelectedPage is { } page:
                    settings.SelectPage(page);
                    Dispatcher.UIThread.Post(() => FocusSection(page), DispatcherPriority.Loaded);
                    args.Handled = true;
                    break;
                case Key.Escape:
                    settings.Search = "";
                    args.Handled = true;
                    break;
            }
        }
    }

    protected override void OnKeyDown(KeyEventArgs args)
    {
        base.OnKeyDown(args);
        if (ProjectSettingsView.OwnsShortcutKey(args) || SettingsSearchOwnsComposition(args.Key) || AutoSettleDaysOwnsComposition(args)) return;
        if (args.Key == Key.Escape && !args.Handled && !ProjectIconOverlay.IsVisible)
        {
            if (args.KeyModifiers == KeyModifiers.None && !HasSettingsOverlay &&
                FocusManager?.GetFocusedElement() is TextBox { Name: "InterfaceFontInput", IsEffectivelyVisible: true } font &&
                _settings is { } settings && ReferenceEquals(font.DataContext, settings))
                return;
            if (_activeSheet == ScheduledEditorOverlay || _scheduledEditor?.EditorOpen == true)
                _scheduledEditor?.CancelCommand.Execute(null);
            else if (HasSettingsOverlay)
                _settings?.CloseOverlaysCommand.Execute(null);
            else
                Close();

            args.Handled = true;
        }
    }

    // Cooperate with the native text input path and leave the event unhandled
    // here, including Escape bubbling back to the settings window.
    private bool SettingsSearchOwnsComposition(Key key) => SettingsSearch.IsKeyboardFocusWithin &&
        (key is Key.ImeProcessed or Key.DeadCharProcessed ||
         SettingsSearch.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => presenter.PreeditText is { Length: > 0 }));

    private bool HasSettingsOverlay => _scheduledEditor?.EditorOpen == true || _settings is { IsAddProviderOpen: true } or { IsProviderInstanceOpen: true }
        or { IsAddEnvironmentOpen: true } or { IsResetConfirmOpen: true };

    private void FocusSection(SettingsPage page)
    {
        if (_settings?.SelectedPage == page)
            SettingsDetail.Focus();
    }
}
