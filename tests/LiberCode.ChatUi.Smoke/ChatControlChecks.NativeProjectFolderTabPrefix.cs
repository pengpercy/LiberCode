using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectFolderTabPrefix(bool dark)
    {
        var fixture = Directory.CreateTempSubdirectory("lc-folder-tab-prefix-");
        var previousHome = Environment.GetEnvironmentVariable("HOME");
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread("folder-tab-fixture", "Fixture", "Offline path completion", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = thread };
        var flyout = new WorkspaceFlyout { DataContext = workspace };
        var window = new Window
        {
            Content = flyout, Width = 860, Height = 620,
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
        };
        try
        {
            Environment.SetEnvironmentVariable("HOME", fixture.FullName);
            Require(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) == fixture.FullName,
                "the local folder browser uses only this test's private home");
            foreach (var name in new[] { "OpenAI", "OpenSourced", "reopen", "photos", "Dash-foo", "Dash-fork",
                "😀one", "😀other", "顔😀one", "顔😁two" })
                fixture.CreateSubdirectory(name);
            var projectsBefore = workspace.Projects.ToArray();
            window.Show();
            window.Activate();
            workspace.OpenAddProjectCommand.Execute(null);
            var source = flyout.FindControl<TextBox>("ProjectSourceField")!;
            var input = flyout.FindControl<TextBox>("ProjectPathField")!;
            var list = flyout.FindControl<ListBox>("ProjectFolderList")!;
            WaitFor(() => source.IsEffectivelyVisible && source.IsFocused, "real Add Project source picker is focused");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            // Both the default directory and typed path belong to the private fixture.
            var typed = Path.Combine(fixture.FullName, "op");
            var expected = Path.Combine(fixture.FullName, "Open");
            input.Text = typed;
            WaitFor(() => input.IsEffectivelyVisible && input.IsFocused && Rows("OpenAI", "OpenSourced"),
                "typed fixture parent publishes exactly two directory rows without selection");
            MoveCaretToEnd();
            Require(list.GetVisualDescendants().OfType<ListBoxItem>().Count(item => item.IsEffectivelyVisible &&
                item.Bounds.Width > 0 && item.DataContext is ProjectFolderChoice) == 2,
                "both published native rows are physically mounted");
            Console.WriteLine("Project folder prefix preflight: real focused path editor and two mounted fixture directories.");
            Tab();
            Console.WriteLine(input.Text == typed ? "Project folder prefix: input unchanged after Tab." :
                input.Text == expected ? "Project folder prefix: common spelling inserted after Tab." :
                "Project folder prefix: unexpected input after Tab.");
            Require(input.Text == expected && input.IsFocused && input.CaretIndex == expected.Length,
                "Project folder prefix red: actual Tab must extend only the typed basename and retain focus.");
            WaitFor(() => Rows("OpenAI", "OpenSourced"), "the same parent still supplies both rows");
            Tab();
            Pump(50);
            Require(input.Text == expected && !input.IsFocused,
                "a second Tab without an extension leaves the field in the normal focus order");

            var dash = Path.Combine(fixture.FullName, "Da");
            input.Text = dash;
            WaitFor(() => Rows("Dash-foo", "Dash-fork"), "the nonletter common-prefix fixture rows mount");
            Require(input.Focus(), "focus typed path before testing nonletter prefix");
            MoveCaretToEnd();
            Tab();
            Require(input.Text == dash && !input.IsFocused, "a common prefix containing a dash is not inserted");

            input.Text = typed;
            WaitFor(() => Rows("OpenAI", "OpenSourced"), "the two ordinary rows mount again");
            Require(input.Focus(), "focus the existing partial path");
            MoveCaretToEnd();
            input.SelectionStart = typed.Length - 1;
            Tab();
            Require(input.Text == typed && !input.IsFocused, "a selected character is not replaced by a prefix action");

            var emojiTyped = Path.Combine(fixture.FullName, "😀");
            var emojiExpected = Path.Combine(fixture.FullName, "😀o");
            TypePath(emojiTyped, "😀one", "😀other");
            Tab();
            Require(input.Text == emojiExpected && input.IsFocused && input.CaretIndex == emojiExpected.Length &&
                input.SelectionStart == input.SelectionEnd && list.SelectedItem is null,
                "native Unicode folder Tab prefix red: the exact emoji basename extends only to the common 😀o without selecting a folder");

            var diverging = Path.Combine(fixture.FullName, "顔");
            TypePath(diverging, "顔😀one", "顔😁two");
            Tab();
            Require(input.Text == diverging && !input.IsFocused && list.SelectedItem is null,
                "different complete emoji with a shared UTF-16 high surrogate neither extend the basename nor consume normal Tab");

            Require(workspace.IsAddProjectOpen && workspace.Projects.SequenceEqual(projectsBefore) &&
                workspace.ActiveThread?.ThreadId == thread.ThreadId && engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                "the genuine browse surface adds no project and sends no conversation");
            Console.WriteLine("Project folder prefix green: real Tab, same parent, preserved fallback and no project addition.");

            bool Rows(params string[] names) => list.SelectedItem is null && list.ItemsSource is ProjectFolderChoice[] rows &&
                rows.Select(row => row.Name).Order(StringComparer.Ordinal).SequenceEqual(names) &&
                rows.All(row => row.Icon == "FolderIcon" && Path.GetDirectoryName(row.Path) == fixture.FullName);

            void TypePath(string path, params string[] names)
            {
                Require(input.IsFocused || input.Focus(), "the native path editor receives focus for the exact Unicode input");
                input.SelectAll();
                window.KeyTextInput(path);
                WaitFor(() => input.IsFocused && input.Text == path && Rows(names) &&
                    list.GetVisualDescendants().OfType<ListBoxItem>().Count(item => item.IsEffectivelyVisible &&
                        item.Bounds is { Width: > 0, Height: > 0 } && item.DataContext is ProjectFolderChoice row &&
                        names.Contains(row.Name, StringComparer.Ordinal)) == 2,
                    "actual Unicode input publishes both mounted same-parent directory rows without selecting either");
                MoveCaretToEnd();
            }

            void MoveCaretToEnd()
            {
                input.CaretIndex = input.Text!.Length;
                input.SelectionStart = input.SelectionEnd = input.CaretIndex;
            }

            void Tab()
            {
                window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                Pump(70);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace, null);
            Environment.SetEnvironmentVariable("HOME", previousHome);
            fixture.Delete(recursive: true);
        }
    }
}
