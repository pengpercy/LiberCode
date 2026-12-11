using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;
internal static partial class ChatControlChecks
{
    internal static void NativeInspectorFindRouting()
    {
        var store = new InMemoryOrchestrationEngine();
        var thread = store.CreateThread("inspector-find-fixture", "Fixture", "Inspect native panes", Selection);
        store.AppendTurn(thread.ThreadId, "A needle in the conversation", "A reply", Selection);
        var vm = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = store.GetThread(thread.ThreadId), IsRightPanelOpen = true
        };
        var window = new MainWindow { Width = 1280, Height = 760, DataContext = vm };
        bool? findHandled = null;
        window.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.Key == Key.F) findHandled = args.Handled;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        window.Show();
        try
        {
            Pump(180);
            var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
            vm.SelectInspectorTabCommand.Execute("Diff");
            Pump(120);
            var diffRefresh = inspector.GetVisualDescendants().OfType<Button>().Single(b =>
                b.IsEffectivelyVisible && ReferenceEquals(b.Command, vm.RefreshDiffFilesCommand));
            Require(vm.IsDiffTab && diffRefresh.Focus() && diffRefresh.IsFocused,
                "the real visible Diff surface owns native Find");
            PressFind();
            var diffUntouched = findHandled == false && !vm.IsThreadFindOpen && diffRefresh.IsFocused;
            if (vm.IsThreadFindOpen) vm.CloseThreadFindCommand.Execute(null);

            vm.SelectInspectorTabCommand.Execute("Files");
            Pump(120);
            var search = inspector.GetVisualDescendants().OfType<TextBox>().Single(t =>
                t.IsEffectivelyVisible && t.PlaceholderText is ("搜索文件" or "Search files"));
            vm.FileTreeSearchQuery = "existing filter";
            Pump(50);
            Require(search.Text == "existing filter", "the real file filter already has authored text");
            var filesRefresh = inspector.GetVisualDescendants().OfType<Button>().Single(b =>
                b.IsEffectivelyVisible && ReferenceEquals(b.Command, vm.RefreshFileTreeCommand));
            Require(vm.IsFilesTab && filesRefresh.Focus() && filesRefresh.IsFocused && !search.IsFocused,
                "the real Files toolbar owns the shortcut before its search field has focus");
            PressFind();
            var filesOwnsFind = findHandled == true && search.IsFocused && !vm.IsThreadFindOpen;
            Require(search.Text == "existing filter" && vm.FileTreeSearchQuery == "existing filter",
                "Find only focuses the existing file field and does not erase its query");
            if (filesOwnsFind)
            {
                search.SelectAll();
                window.KeyTextInput("needle");
                Pump(100);
                Require(vm.FileTreeSearchQuery == "needle", "native keyboard input reached the actual file filter binding");
            }
            Require(diffUntouched && filesOwnsFind,
                $"focused Diff must leave transcript Find closed, and focused Files must use its own search (Diff={diffUntouched}, Files={filesOwnsFind})");

            var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
            Require(composer.Focus(), "the real main composer takes focus");
            PressFind();
            Require(findHandled == true && vm.IsThreadFindOpen, "normal conversation focus still opens transcript Find");
        }
        finally { window.Close(); }

        void PressFind()
        {
            findHandled = null;
            var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            window.KeyPress(Key.F, modifier, PhysicalKey.F, "f");
            window.KeyRelease(Key.F, modifier, PhysicalKey.F, "f");
            Pump(120);
        }
    }
}
