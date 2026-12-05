using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ComposerProviderQuestionPanel : UserControl
{
    public ComposerProviderQuestionPanel() => InitializeComponent();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || DataContext is not ComposerProviderQuestion { IsEditable: true } question ||
            e.Source is not Control source || (!ReferenceEquals(source, this) && !this.IsVisualAncestorOf(source)) ||
            source is TextBox || source.FindAncestorOfType<TextBox>() is not null)
            return;

        var index = e.Key switch
        {
            >= Key.D1 and <= Key.D9 => e.Key - Key.D1,
            >= Key.NumPad1 and <= Key.NumPad9 => e.Key - Key.NumPad1,
            _ => -1
        };
        if (index < 0 || index >= question.Choices.Count) return;
        var option = question.Choices[index];
        if (!question.ChooseCommand.CanExecute(option)) return;
        e.Handled = true;
        // Shortcut selection is never a response. Next and Submit still need an explicit action.
        question.ChooseCommand.Execute(option);
    }
}
