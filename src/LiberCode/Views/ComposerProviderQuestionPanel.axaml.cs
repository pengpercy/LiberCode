using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ComposerProviderQuestionPanel : UserControl
{
    public ComposerProviderQuestionPanel() => InitializeComponent();

    private async void AddQuestionAttachment(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not ComposerProviderQuestion question ||
            TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage ||
            question.BeginAttachmentPick() is not { } pick) return;
        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiText.T("添加附件"), AllowMultiple = true
            });
            try
            {
                foreach (var file in files)
                {
                    pick.Token.ThrowIfCancellationRequested();
                    await using var stream = await file.OpenReadAsync();
                    await question.AddPickedAttachmentAsync(pick, file.Name, stream);
                }
            }
            finally { foreach (var file in files) file.Dispose(); }
        }
        catch (OperationCanceledException) when (pick.Token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            if (!pick.Token.IsCancellationRequested) question.ReportAttachmentPickFailure();
        }
        finally { question.EndAttachmentPick(pick); }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || DataContext is not ComposerProviderQuestion { IsEditable: true } question ||
            e.Source is not Control source || (!ReferenceEquals(source, this) && !this.IsVisualAncestorOf(source)) ||
            source is TextBox || source.FindAncestorOfType<TextBox>() is not null)
            return;

        e.Handled = TryChooseDigit(question, e.Key);
    }

    internal static bool TryChooseDigit(ComposerProviderQuestion question, Key key)
    {
        var index = key switch
        {
            >= Key.D1 and <= Key.D9 => key - Key.D1,
            >= Key.NumPad1 and <= Key.NumPad9 => key - Key.NumPad1,
            _ => -1
        };
        if (index < 0 || index >= question.Choices.Count) return false;
        var option = question.Choices[index];
        if (!question.ChooseCommand.CanExecute(option)) return false;
        // Shortcut selection is never a response. Next and Submit still need an explicit action.
        question.ChooseCommand.Execute(option);
        return true;
    }
}
