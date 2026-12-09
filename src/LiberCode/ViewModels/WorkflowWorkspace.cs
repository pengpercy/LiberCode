namespace LiberCode.ViewModels;
public sealed partial class MainWindowViewModel
{
    internal string? LocalWorkflowDatabase => PersistentEngine?.DatabasePath is { } path ? path + ".workflows" : null;
}
