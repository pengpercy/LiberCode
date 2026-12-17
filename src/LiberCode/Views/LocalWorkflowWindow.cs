using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Automation;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.Views;

internal sealed class LocalWorkflowWindow : Window
{
    private readonly SqliteWorkflowDesktopStore _store;
    private readonly TextBox _editor = new()
    {
        Name = "WorkflowEditor", AcceptsReturn = true, Height = 122, TextWrapping = TextWrapping.Wrap,
        MaxLength = WorkflowLocalPlan.MaximumTextLength, Classes = { "mono" }
    };
    private readonly TextBlock _status = new() { Name = "WorkflowStatus", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _preview = new() { TextWrapping = TextWrapping.Wrap, Classes = { "mono" } };
    private readonly StackPanel _steps = new() { Name = "WorkflowSteps", Spacing = 4 };
    private readonly StackPanel _history = new() { Name = "WorkflowHistory", Spacing = 3 };
    private readonly Button _save = ActionButton("WorkflowSave", "保存");
    private readonly Button _prepare = ActionButton("WorkflowPreview", "预览运行");
    private readonly Button _confirm = ActionButton("WorkflowConfirm", "确认运行");
    private readonly Button _cancel = ActionButton("WorkflowCancel", "取消");
    private readonly Button _reload = ActionButton("WorkflowReload", "放弃草稿并重新加载");
    private readonly DispatcherTimer _watch = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private bool _reading;
    private bool _saveKeyHeld;
    private int _definitionVersion;
    private string? _baseline;
    private CancellationTokenSource? _run;
    private string? _confirmedText;

    public LocalWorkflowWindow(SqliteWorkflowDesktopStore store)
    {
        _store = store;
        Title = UiText.T("本地工作流");
        Width = 650;
        Height = 680;
        MinWidth = 450;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        AutomationProperties.SetName(_editor, Title);
        AutomationProperties.SetHelpText(_editor, UiText.T("每行：步骤 ID | 动作 | 值 | 可选依赖（逗号分隔）。只支持本地延迟和系统检测。"));
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _editor.Text = _baseline = _store.ReadDefinition();
        _reload.IsVisible = false;
        _reload.Click += (_, _) =>
        {
            if (_run is not null || !_reload.IsVisible) return;
            try { ObserveDefinition(_store.ReadDefinition(), discard: true); }
            catch (System.Data.Common.DbException) { ShowStorageError(); }
        };
        _watch.Tick += CheckDefinition;
        Opened += (_, _) => _watch.Start();
        Closed += (_, _) => { _watch.Stop(); _definitionVersion++; };
        _editor.PlaceholderText = "wait | delay | 500\ncheck | platform | linux | wait";
        _save.Click += (_, _) => Save();
        _editor.AddHandler(KeyDownEvent, SaveFromEditor, RoutingStrategies.Tunnel);
        _editor.AddHandler(KeyUpEvent, ReleaseSaveKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        _editor.LostFocus += (_, _) => _saveKeyHeld = false;
        Deactivated += (_, _) => _saveKeyHeld = false;
        _prepare.Click += (_, _) => Prepare();
        _confirm.Click += async (_, _) => await ConfirmAsync();
        _cancel.Click += (_, _) =>
        {
            if (_run is { } run)
            {
                _cancel.IsEnabled = false;
                run.Cancel();
            }
            else ResetConfirmation();
        };
        _editor.TextChanged += (_, _) =>
        {
            if (_run is null) ResetConfirmation();
        };
        Closing += (_, args) =>
        {
            if (_run is null) return;
            args.Cancel = true;
            _status.Text = UiText.T("请先取消运行，或等待运行结束。");
            _cancel.Focus();
        };
        Opened += (_, _) => _editor.Focus();
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, Children = { _save, _prepare, _confirm, _cancel, _reload } };
        foreach (var control in actions.Children.OfType<Control>()) control.Margin = new Thickness(0, 0, 8, 0);
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 9,
                Children =
                {
                    new TextBlock { Text = Title, FontSize = 18, FontWeight = FontWeight.SemiBold },
                    new TextBlock { TextWrapping = TextWrapping.Wrap, Text = AutomationProperties.GetHelpText(_editor) },
                    _editor, actions, _status, _preview, _steps,
                    new TextBlock { Text = UiText.T("最近运行"), FontWeight = FontWeight.SemiBold },
                    _history
                }
            }
        };
        ResetConfirmation();
        RenderHistory();
    }

    private static Button ActionButton(string name, string title) => new()
    {
        Name = name, Content = UiText.T(title), Classes = { "soft" }
    };

    private static TextBlock Row(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private bool ReadPlan(out WorkflowLocalPlan? plan)
    {
        if (WorkflowLocalPlan.TryParse(_editor.Text, out plan, out var error)) return true;
        _status.Text = error;
        return false;
    }

    private async void CheckDefinition(object? sender, EventArgs args)
    {
        if (!IsActive || _reading || _run is not null) return;
        _reading = true;
        var version = _definitionVersion;
        try
        {
            var source = await Task.Run(_store.ReadDefinition);
            // A read begun before our own save, reload, run or close cannot publish stale text.
            if (version == _definitionVersion && IsActive && _run is null) ObserveDefinition(source);
        }
        catch (System.Data.Common.DbException)
        {
            if (version == _definitionVersion && IsActive) ShowStorageError();
        }
        finally { _reading = false; }
    }

    private void ObserveDefinition(string? source, bool discard = false)
    {
        if (!discard && source == _baseline)
        {
            if (_reload.IsVisible)
            {
                SetConflict(false);
                _status.Text = "";
            }
            return;
        }
        ResetConfirmation();
        if (!discard && (_editor.Text ?? "") != (_baseline ?? ""))
        {
            SetConflict(true);
            return;
        }

        _definitionVersion++;
        _editor.Text = _baseline = source;
        SetConflict(false);
        _status.Text = UiText.T("已从磁盘重新加载。");
    }

    private void SetConflict(bool conflict)
    {
        _reload.IsVisible = conflict;
        _save.IsEnabled = _prepare.IsEnabled = !conflict;
        if (conflict)
            _status.Text = UiText.T("工作流已在其他窗口更改。已保留当前草稿，请先复制需要保留的内容。");
    }

    internal static bool IsEditorSaveChord(Key key, KeyModifiers modifiers, bool mac) =>
        key == Key.S && modifiers == (mac ? KeyModifiers.Meta : KeyModifiers.Control);

    private void SaveFromEditor(object? sender, KeyEventArgs args)
    {
        if (args.Handled || !IsEditorSaveChord(args.Key, args.KeyModifiers, OperatingSystem.IsMacOS()) ||
            !ReferenceEquals(sender, _editor) || !IsActive || !_editor.IsFocused ||
            !_editor.IsEffectivelyEnabled || _editor.IsReadOnly ||
            _editor.GetVisualDescendants().OfType<TextPresenter>()
                .Any(presenter => presenter.PreeditText is { Length: > 0 }))
            return;

        // Exact modifiers reject AltGr's Ctrl+Alt as well as modified saves.
        args.Handled = true;
        if (_saveKeyHeld) return;
        _saveKeyHeld = true;
        Save();
    }

    private void ReleaseSaveKey(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.S || args.PhysicalKey == PhysicalKey.S)
            _saveKeyHeld = false;
    }

    private void Save()
    {
        if (_run is not null || _reload.IsVisible || !ReadPlan(out _)) return;
        try
        {
            var draft = _editor.Text!;
            if (!_store.TrySaveDefinition(_baseline, draft))
            {
                ResetConfirmation();
                SetConflict(true);
                return;
            }
            _definitionVersion++;
            _baseline = draft;
            _status.Text = UiText.T("工作流已保存。");
        }
        catch (Exception) { ShowStorageError(); }
    }

    private void Prepare()
    {
        if (_run is not null || _reload.IsVisible || !ReadPlan(out var plan)) return;
        _confirmedText = _editor.Text;
        _status.Text = UiText.T("检查以下顺序，再确认本地运行。预览不会执行步骤。");
        _preview.Text = string.Join(Environment.NewLine, plan!.DescribeExecution());
        _confirm.IsVisible = _cancel.IsVisible = true;
        _confirm.Focus();
    }

    private void ResetConfirmation()
    {
        _confirmedText = null;
        _preview.Text = "";
        _confirm.IsVisible = _cancel.IsVisible = false;
    }

    private async Task ConfirmAsync()
    {
        if (_run is not null || _confirmedText is not { } text || _editor.Text != text || !ReadPlan(out var plan)) return;
        // The source can change between preview and confirmation, before the next check.
        try
        {
            var current = _store.ReadDefinition();
            if (current != _baseline)
            {
                ObserveDefinition(current);
                return;
            }
        }
        catch (System.Data.Common.DbException) { ShowStorageError(); return; }
        _definitionVersion++;
        var run = new CancellationTokenSource();
        _run = run;
        _editor.IsReadOnly = true;
        _save.IsEnabled = _prepare.IsEnabled = false;
        _confirm.IsVisible = false;
        _cancel.IsVisible = _cancel.IsEnabled = true;
        _cancel.Focus();
        _status.Text = UiText.T("正在运行本地工作流…");
        Guid id = Guid.Empty;
        var observations = new List<WorkflowStepObservation>();
        try
        {
            id = _store.BeginRun(text);
            RenderSteps(plan!, observations);
            var result = await plan!.RunAsync(id, observation =>
            {
                if (!_store.Record(id, observation)) throw new InvalidOperationException("Workflow receipt rejected.");
                var snapshot = observations.Append(observation).ToArray();
                observations.Add(observation);
                Dispatcher.UIThread.Post(() => { if (ReferenceEquals(run, _run)) RenderSteps(plan, snapshot); });
            }, run.Token);
            if (!_store.Finish(id, result.Status)) throw new InvalidOperationException("Workflow outcome rejected.");
            _status.Text = UiText.T(StatusLabel(result.Status.ToString()));
            RenderSteps(plan, result.Observations, terminal: true);
            RenderHistory();
        }
        catch (Exception)
        {
            if (id != Guid.Empty) try { _store.MarkInterrupted(); } catch (Exception) { }
            ShowStorageError();
        }
        finally
        {
            _run = null;
            run.Dispose();
            _editor.IsReadOnly = false;
            _save.IsEnabled = _prepare.IsEnabled = true;
            ResetConfirmation();
            _prepare.Focus();
        }
    }

    private void RenderSteps(WorkflowLocalPlan plan, IReadOnlyList<WorkflowStepObservation> observations, bool terminal = false)
    {
        _steps.Children.Clear();
        foreach (var step in WorkflowStepProjection.Project(plan.Definitions, observations).Steps)
        {
            var label = terminal && step.Status is WorkflowProjectedStatus.Ready or WorkflowProjectedStatus.Waiting
                ? "未运行" : StatusLabel(step.Status.ToString());
            _steps.Children.Add(Row($"{step.Id} · {UiText.T(label)}"));
        }
    }

    private void RenderHistory()
    {
        _history.Children.Clear();
        foreach (var run in _store.ReadRecent())
        {
            var button = new Button
            {
                Content = $"{run.StartedAt.ToLocalTime():g} · {UiText.T(StatusLabel(run.State))}",
                HorizontalAlignment = HorizontalAlignment.Left, Classes = { "soft" }
            };
            button.Click += (_, _) =>
            {
                if (_run is not null || !WorkflowLocalPlan.TryParse(run.Definition, out var plan, out _)) return;
                _status.Text = UiText.T(StatusLabel(run.State));
                RenderSteps(plan!, run.Observations, terminal: run.State != "Running");
            };
            _history.Children.Add(button);
        }
    }

    private void ShowStorageError() => _status.Text = UiText.T("无法保存本地工作流或运行记录。请检查数据库后重试。");

    private static string StatusLabel(string status) => status switch
    {
        "Running" => "运行中",
        "Succeeded" => "成功",
        "Failed" => "失败",
        "Cancelled" => "已取消",
        "TimedOut" => "已超时",
        "Interrupted" => "已中断",
        "Blocked" => "被阻止",
        "Waiting" => "等待依赖",
        "Ready" => "就绪",
        _ => status
    };
}
