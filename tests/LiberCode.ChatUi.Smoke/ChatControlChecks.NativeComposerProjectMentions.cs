using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 composerThreadItems.test.ts:14, through the mounted composer.
    internal static void NativeComposerProjectMentions()
    {
        var root = Directory.CreateTempSubdirectory("libercode-project-reference-");
        try
        {
            var cwd = root.CreateSubdirectory("source").FullName;
            File.WriteAllText(Path.Combine(cwd, "common.md"), "fixture");
            // An offline registration suffices. The target is deliberately never created.
            var folder = Path.Combine(root.FullName, "Shared code");
            const string title = "Common library";
            var engine = new InMemoryOrchestrationEngine();
            var reply = new ModelSelection("fixture", ProviderDriverKind.Codex, "local", "default");
            var thread = engine.CreateThread("source", "Source", "References", reply);
            var vm = new MainWindowViewModel(engine, staticPreview: true);
            vm.ActiveThread = null;
            var source = vm.Projects.IndexOf(vm.Projects.Single(project => project.Id == "source"));
            vm.Projects[source] = new("source", "Source", "local", cwd);
            var target = vm.Projects.Count;
            vm.Projects.Add(Registered());
            vm.Projects.Add(new("remote", title, "remote", folder, configuration: new() { RemoteHost = "other" }));
            vm.Projects.Add(new("archived", title, "local", folder, configuration: new() { Archived = true }));
            vm.Projects.Add(new("libercode-local-scratch", title, "local", folder));
            var driver = ProviderDriverKind.Codex;
            ProviderInstanceInfo[] catalog =
            [
                new("fixture", driver, "Fixture", "", true, true, [new("local", "Common model", driver, [], "")])
            ];
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, catalog);
            vm.ActiveThread = thread;
            var composer = new Composer { DataContext = vm, VerticalAlignment = VerticalAlignment.Bottom };
            var window = new Window { Width = 900, Height = 620, Content = composer };
            try
            {
                window.Show();
                Pump(130);
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var rows = composer.FindControl<ItemsControl>("SuggestionRows")!;
                Draft("Review @COMMON");
                WaitFor(() => vm.ComposerSuggestions.Any(row => row.Detail == "common.md") &&
                    rows.ContainerFromIndex(0) is { IsEffectivelyVisible: true, Bounds.Height: > 0 },
                    "the source file query completed in the mounted menu");
                Require(vm.ComposerSuggestions is [{ InsertText: "model:fixture/local", IsSelected: true },
                        { Label: title, IconKey: "FolderIcon" } project, { Detail: "common.md" }] &&
                    project.Detail == folder, "the registered project sits between the matching model and file");
                Press(Key.Down, PhysicalKey.ArrowDown);
                WaitFor(() => rows.ContainerFromIndex(1) is { IsEffectivelyVisible: true, Bounds.Height: > 0 } row &&
                    ReferenceEquals(row.DataContext, vm.ComposerSuggestions[1]) && vm.ComposerSuggestions[1].IsSelected,
                    "keyboard navigation reaches the exact local project");
                Press(Key.Tab, PhysicalKey.Tab);
                var link = ComposerFileLink.SerializeReadableSelection(folder)!;
                var inserted = $"Review {link} ";
                Require(link.StartsWith("[Shared code](", StringComparison.Ordinal) &&
                    link.EndsWith("Shared%20code)", StringComparison.Ordinal) &&
                    input.Text == inserted + " later" && vm.ComposerText == input.Text &&
                    input.CaretIndex == inserted.Length && input.IsFocused && !vm.IsComposerMenuOpen,
                    "Tab inserts only the project path link and keeps the original spaces, suffix and caret");

                var undo = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.Z, undo, PhysicalKey.Z, "z");
                window.KeyRelease(Key.Z, undo, PhysicalKey.Z, "z");
                WaitFor(() => input.Text == "Review @COMMON  later" && vm.ComposerText == input.Text,
                    "one Undo restores the exact query");

                Draft("Check @shared");
                WaitFor(ProjectOnly, "the host folder, not just the project title, matches");
                Press(Key.Enter, PhysicalKey.Enter);
                Require(input.Text == $"Check {link}  later" && !vm.IsComposerMenuOpen,
                    "Enter accepts a folder reference instead of sending the prompt");
                Draft("Files @");
                WaitFor(() => vm.ComposerSuggestions.Any(row => row.Detail == "common.md"), "bare @ resolves files");
                Require(vm.ComposerSuggestions is [{ Detail: "common.md" }], "bare @ remains file-only");
                Press(Key.Escape, PhysicalKey.Escape);

                Reject("Replaced", () => vm.Projects[target] = Registered());
                Reject("Renamed", () => vm.Projects[target].Configuration = new() { Title = "Moved title" });
                vm.Projects[target] = Registered();
                Reject("Archived", () => vm.Projects[target].Configuration = new() { Archived = true });
                vm.Projects[target] = Registered();
                Reject("Remote", () => vm.Projects[target].Configuration = new() { RemoteHost = "other" });
                vm.Projects[target] = Registered();
                Reject("Removed", () => vm.Projects.RemoveAt(target));
                vm.Projects.Insert(target, Registered());
                Reject("Source", () => vm.Projects[source] = new("source", "Source", "local", cwd));

                Require(vm.ActiveThread?.ThreadId == thread.ThreadId && vm.SelectedProvider?.InstanceId == reply.InstanceId &&
                    vm.SelectedModel?.Id == reply.ModelId && vm.Attachments.Count == 0 &&
                    engine.GetThread(thread.ThreadId) is { Turns.Count: 0 } stored && stored.Selection == reply,
                    "project references never switch, send or attach a directory");

                bool ProjectOnly() => vm.ComposerSuggestions is [{ Label: title, IsSelected: true } row] &&
                    row.Detail == folder && vm.IsComposerMenuOpen;
                void Reject(string label, Action change)
                {
                    var prefix = label + " @shared";
                    Draft(prefix);
                    WaitFor(ProjectOnly, "a current local target exists before " + label);
                    change();
                    Press(Key.Tab, PhysicalKey.Tab);
                    Require(input.Text == prefix + "  later" && vm.ComposerText == input.Text &&
                        !vm.IsComposerMenuOpen, "a revoked project cannot be inserted: " + label);
                }
                void Draft(string prefix)
                {
                    Require(input.Focus(), "focus the native composer");
                    input.Text = prefix + "  later";
                    input.CaretIndex = input.SelectionStart = input.SelectionEnd = prefix.Length;
                }
                void Press(Key key, PhysicalKey physical)
                {
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                    Pump(90);
                }
            }
            finally { window.Close(); }

            ProjectOption Registered() => new("common", title, "local", folder);
        }
        finally { root.Delete(recursive: true); }
    }
}
