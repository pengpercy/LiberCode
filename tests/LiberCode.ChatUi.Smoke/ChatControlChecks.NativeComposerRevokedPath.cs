using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeComposerRevokedPath()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-revoked-mention-");
        try
        {
            var a = temp.CreateSubdirectory("A").FullName;
            var b = temp.CreateSubdirectory("B").FullName;
            var x = temp.CreateSubdirectory("X").FullName;
            File.WriteAllText(Path.Combine(a, "meter-local.ts"), "local");
            File.WriteAllText(Path.Combine(x, "meter.ts"), "tracked");
            var key = ProjectConfiguration.SettingKey("a");
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "test.db"));
            store.WriteSettings([
                ("providers.enableUpdateChecks", "false"), ("project.location:a", a), ("project.location:b", b),
                (key, new ProjectConfiguration { Folders = [new TrackedProjectFolder(x, "External")] }.Serialize())
            ]);
            var first = store.CreateThread("a", "A", "Mentions", Selection);
            var second = store.CreateThread("b", "B", "Other", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = first };
            var composer = new Composer { DataContext = vm, VerticalAlignment = VerticalAlignment.Bottom };
            var window = new Window { Width = 900, Height = 590, Content = composer };
            try
            {
                window.Show();
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var settings = vm.Settings;
                var project = vm.Projects.Single(p => p.Id == "a");
                settings.SelectedProject = project;
                WaitFor(() => settings.ProjectFolders.Any(row => row.CanUntrack && row.Folder.Path == x),
                    "the actual settings inventory offers removal of A's tracked directory X");
                var tracked = settings.ProjectFolders.Single(row => row.CanUntrack && row.Folder.Path == x);
                var clock = Stopwatch.StartNew();
                Draft("First @meter");
                WaitFor(() => vm.ComposerSuggestions is [{ Label: "@meter.ts", IsSelected: true },
                    { Detail: "meter-local.ts" }], "the warmed A snapshot really includes X ahead of the local file");
                Press(Key.Escape, PhysicalKey.Escape);
                vm.ActiveThread = second;
                Pump(80);
                Require(!vm.IsComposerMenuOpen && string.IsNullOrEmpty(vm.ComposerText),
                    "B has no path query to replace A's cached inventory");
                settings.UntrackProjectFolderCommand.Execute(tracked);
                Require(vm.ActiveThread?.ThreadId == second.ThreadId && project.Configuration.Folders.Length == 0 &&
                    ProjectConfiguration.Read(store.ReadSetting(key)).Folders.Length == 0 &&
                    File.Exists(Path.Combine(x, "meter.ts")), "the grant was removed while A was inactive, not the file");
                vm.ActiveThread = first;
                Pump(80);
                Draft("Revisit @meter");
                WaitFor(() => vm.IsComposerMenuOpen && vm.ComposerSuggestions.Any(row => row.Detail == "meter-local.ts"),
                    "A has a settled result from its still-authorized local root");
                Require(clock.Elapsed < TimeSpan.FromSeconds(12), "the original inventory has not naturally expired");
                Require(vm.ComposerSuggestions is [{ Detail: "meter-local.ts", IsSelected: true }],
                    "the still-warm A inventory cannot offer the removed X after a visit to B");
                Press(Key.Tab, PhysicalKey.Tab);
                Require(vm.ComposerText == "Revisit [meter-local.ts](meter-local.ts) " &&
                    !vm.IsComposerMenuOpen && vm.Attachments.Count == 0 &&
                    store.GetThread(first.ThreadId)!.Turns.Count == 0 && store.GetThread(second.ThreadId)!.Turns.Count == 0,
                    "Tab inserts only the retained local target without attaching or sending");
                Console.WriteLine("Native path revocation: A to B, untrack X, warm A lookup and Tab keep only the authorized local file.");

                void Draft(string text)
                {
                    Require(input.Focus(), "the mounted composer owns mention input");
                    input.Text = text;
                    input.CaretIndex = input.SelectionStart = input.SelectionEnd = text.Length;
                }

                void Press(Key keyCode, PhysicalKey physical)
                {
                    window.KeyPress(keyCode, RawInputModifiers.None, physical, null);
                    window.KeyRelease(keyCode, RawInputModifiers.None, physical, null);
                    Pump(90);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm, null);
            }
        }
        finally { temp.Delete(recursive: true); }
    }
}
