using System.Data.Common;
using Avalonia.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private void AddProjectStashItems(ContextMenu menu)
    {
        var project = new MenuItem { Name = "ComposerProjectStashes" };
        menu.Items.Add(new Separator());
        menu.Items.Add(project);
        menu.Opened += (_, _) =>
        {
            project.Header = UiText.IsEnglish ? "Restore from This Project" : "取回此项目的暂存";
            project.Items.Clear();
            try
            {
                if (DataContext is MainWindowViewModel workspace)
                    foreach (var choice in workspace.GetProjectComposerStashChoices())
                        project.Items.Add(new MenuItem
                        {
                            Header = MainWindow.ProjectStashMenuLabel(choice.Entry),
                            Command = workspace.RestoreProjectComposerStashChoiceCommand,
                            CommandParameter = choice
                        });
            }
            catch (DbException)
            {
                project.Items.Add(new MenuItem { Header = UiText.T("项目暂存暂不可用"), IsEnabled = false });
            }

            if (project.Items.Count == 0)
                project.Items.Add(new MenuItem { Header = UiText.T("没有可用的项目暂存"), IsEnabled = false });
        };
    }
}
