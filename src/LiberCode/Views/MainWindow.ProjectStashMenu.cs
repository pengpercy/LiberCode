using System.Data.Common;
using System.Text;
using Avalonia.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private void UpdateProjectStashMenu(object? sender, EventArgs args)
    {
        if (sender is not NativeMenu menu) return;
        menu.Items.Clear();

        if (DataContext is MainWindowViewModel workspace)
        {
            try
            {
                foreach (var choice in workspace.GetProjectComposerStashChoices())
                    menu.Items.Add(new NativeMenuItem
                    {
                        Header = ProjectStashMenuLabel(choice.Entry),
                        Command = workspace.RestoreProjectComposerStashChoiceCommand,
                        CommandParameter = choice
                    });
            }
            catch (DbException)
            {
                menu.Items.Add(new NativeMenuItem { Header = UiText.T("项目暂存暂不可用"), IsEnabled = false });
            }
        }

        if (menu.Items.Count == 0)
            menu.Items.Add(new NativeMenuItem { Header = UiText.T("没有可用的项目暂存"), IsEnabled = false });
    }

    internal static string ProjectStashMenuLabel(LiberCode.Core.Persistence.ProjectComposerStashEntry entry)
    {
        var preview = string.IsNullOrWhiteSpace(entry.Preview) && entry.HasAttachments
            ? UiText.T("含附件的暂存") : MenuSnippet(entry.Preview, 62, entry.IsTruncated);
        if (entry.HasReply)
            preview += UiText.IsEnglish ? " (without reply reference)" : "（不带入回复引用）";
        return $"{MenuSnippet(entry.SourceTitle, 34)}: {preview}";
    }

    private void UpdateThreadStashMenu(object? sender, EventArgs args)
    {
        if (sender is not NativeMenu menu) return;
        menu.Items.Clear();

        if (DataContext is MainWindowViewModel workspace)
        {
            try
            {
                foreach (var choice in workspace.GetThreadComposerStashChoices())
                    menu.Items.Add(new NativeMenuItem
                    {
                        Header = string.IsNullOrWhiteSpace(choice.Entry.Preview) && (choice.Entry.HasAttachments || choice.Entry.HasReply)
                            ? UiText.T(choice.Entry.HasAttachments ? "含附件的暂存" : "含回复的暂存")
                            : MenuSnippet(choice.Entry.Preview, 62, choice.Entry.IsTruncated),
                        Command = workspace.RestoreThreadComposerStashChoiceCommand,
                        CommandParameter = choice
                    });
            }
            catch (DbException)
            {
                menu.Items.Add(new NativeMenuItem { Header = UiText.T("会话暂存暂不可用"), IsEnabled = false });
            }
        }

        if (menu.Items.Count == 0)
            menu.Items.Add(new NativeMenuItem { Header = UiText.T("此会话没有可用的暂存"), IsEnabled = false });
    }

    private static string MenuSnippet(string text, int maxRunes, bool isTruncated = false)
    {
        var label = new StringBuilder();
        var needsSpace = false;
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                needsSpace = label.Length > 0;
                continue;
            }
            if (count == maxRunes)
            {
                isTruncated = true;
                break;
            }
            if (needsSpace) label.Append(' ');
            needsSpace = false;
            label.Append(rune);
            count++;
        }
        if (isTruncated) label.Append('…');
        return label.Length == 0 ? "…" : label.ToString();
    }
}
