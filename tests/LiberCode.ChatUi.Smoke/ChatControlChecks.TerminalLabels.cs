using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void TerminalLabels()
    {
        using var fixture = new TerminalTab("fixture-label", "", "");
        var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var drawer = new TerminalDrawer { DataContext = vm };
        var window = new Window { Width = 560, Height = 350, Content = drawer };
        window.Show();
        try
        {
            Pump(125);
            var add = drawer.FindControl<Button>("TerminalAddButton")!;
            var close = drawer.FindControl<Button>("TerminalCloseButton")!;
            var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
            var observedIds = new HashSet<string>(StringComparer.Ordinal);
            vm.Terminals.Add(fixture);
            var first = Add(1);
            var second = Add(2);
            var third = Add(3);
            var fourth = Add(4);
            Close(fourth);
            Close(second);
            var secondReplacement = Add(2);
            Close(first);
            var firstReplacement = Add(1);
            Require(third.Title == "Terminal 3" && secondReplacement.Id != second.Id &&
                firstReplacement.Id != first.Id && vm.Terminals.Contains(fixture),
                "reused visual numbers do not rename live neighbors, claim unnumbered tabs or recycle session IDs");

            TerminalTab Add(int number)
            {
                Click(window, add);
                var tab = vm.ActiveTerminal!;
                var label = "Terminal " + number.ToString(CultureInfo.InvariantCulture);
                Require(tab.Title == label && AutomationProperties.GetName(canvas) == label &&
                    ReferenceEquals(canvas.Session, tab) && tab.WorkingDirectory is null,
                    $"drawer binds expected '{label}' to its new process-free placeholder, actual '{tab.Title}'");
                Require(observedIds.Add(tab.Id), "each actual terminal tab has a new distinct session ID");
                return tab;
            }

            void Close(TerminalTab tab)
            {
                vm.SelectTerminalCommand.Execute(tab);
                Click(window, close);
                Require(!vm.Terminals.Contains(tab), "the actual drawer close removes only the selected terminal");
            }
        }
        finally
        {
            window.Close();
            foreach (var tab in vm.Terminals) tab.Dispose();
        }
        Console.WriteLine("Terminal labels: real drawer add/close reuses display slots while preserving isolated session IDs.");
    }
}
