using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void OwnerDraftExchangeAcceptance()
    {
        var dir = Directory.CreateTempSubdirectory("lc-draft-owner-smoke-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(dir.FullName, "workspace.db"));
            store.WriteSetting("project.location:fixture-exchange", dir.FullName);
            var target = store.CreateThread("fixture-exchange", "Fixture", "Owner", Selection);
            var other = store.CreateThread("fixture-exchange", "Fixture", "Different conversation", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = target };
            var composer = new Composer { DataContext = vm };
            var window = new Window { Content = composer, Width = 960, Height = 680 };
            window.Show();
            try
            {
                Pump(220);
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var menu = input.ContextMenu!;
                menu.Open(input);
                Pump(120);
                Require(menu.Items.OfType<MenuItem>().Single(it => it.Name == "ImportDraftPackage").IsEnabled,
                    "actual composer menu offers owner draft import for empty scoped draft");
                Require(!menu.Items.OfType<MenuItem>().Single(it => it.Name == "ExportDraftPackage").IsEnabled,
                    "empty draft cannot be exported");
                menu.Close();

                var package = new ComposerDraftExchangePackage(1, "fixture-exchange", target.ThreadId, "unsent draft file", []);
                var review = typeof(Composer).GetMethod("ConfirmDraftPackageAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
                var ready = (Task<bool>)review.Invoke(null, [window, package])!;
                for (var attempt = 0; attempt < 35 && !window.OwnedWindows.Any(child => child.IsVisible); attempt++) Pump(25);
                var dialog = window.OwnedWindows.Single(child => child.IsVisible);
                Require(dialog.GetVisualDescendants().OfType<TextBox>().Any(box => box.IsReadOnly && box.Text == package.Body),
                    "confirmation exposes exact body without changing the editor");
                Click(dialog, dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ConfirmDraftImport"));
                for (var attempt = 0; attempt < 35 && !ready.IsCompleted; attempt++) Pump(25);
                Require(ready.IsCompletedSuccessfully && ready.Result && vm.ComposerText.Length == 0,
                    "confirming preview alone never changes the draft");

                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var scope = typeof(MainWindowViewModel).GetMethod("GetDraftExchangeOwner", flags)!.Invoke(vm, [true, null]);
                var begin = typeof(MainWindowViewModel).GetMethod("BeginComposerImport", flags)!;
                var end = typeof(MainWindowViewModel).GetMethod("EndComposerImport", flags)!;
                var apply = typeof(MainWindowViewModel).GetMethod("ApplyDraftExchange", flags)!;
                var active = begin.Invoke(vm, null)!;
                try
                {
                    Require(scope is not null && (bool)apply.Invoke(vm, [scope, active, package])!,
                        "confirmed owner scope can fill the actual composer draft through its guarded commit");
                }
                finally { end.Invoke(vm, [active]); }
                Require(vm.ComposerText == package.Body && store.ReadComposerDraft(target.ThreadId) == package.Body &&
                    store.ReadComposerDraft(other.ThreadId) is null && store.ReadComposerQueue().Count == 0 &&
                    store.GetThread(target.ThreadId)!.Turns.Count == 0, "import was written only to the exact unsent draft");
            }
            finally
            {
                foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();
                window.Close();
            }
        }
        finally { dir.Delete(recursive: true); }
        Console.WriteLine("Draft exchange: real Composer menu and confirmation, exact owner persistence, no queue or send.");
    }
}
