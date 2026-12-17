using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteProjectPathDescription(bool dark)
    {
        const string full = "/Users/theo/code/web-app";
        const string relative = "code/web-app";
        const string title = "Web App";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("lc-palette-path-description-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "desktop.db"));
            store.WriteSetting("project.location:home", fixture.FullName);
            var home = store.CreateThread("home", "Home", "Offline conversation", Selection);
            store.WriteComposerDraft(home.ThreadId, "Retain this draft");
            var workspace = new MainWindowViewModel(store, staticPreview: true)
            {
                ActiveThread = store.GetThread(home.ThreadId)
            };
            // Project metadata only: do not create, open or probe the frozen path.
            var registered = new ProjectOption("web", title, "local", full,
                new ProjectIconAppearance(ProjectIconKind.Monogram, "WA"));
            workspace.Projects.Add(registered);
            var main = new MainWindow
            {
                Width = 1080, Height = 710, DataContext = workspace,
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light
            };
            main.Show();
            main.Activate();
            try
            {
                Require(workspace.Projects.Any(project => project is { Id: "web", Name: title, Location: full, IsRemote: false }),
                    "the exact frozen home prefix is registered as local project data, not the active working directory");
                WaitFor(() => main.IsActive && main.Bounds.Width > 0, "the real desktop window is active");
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                main.KeyPress(Key.P, primary | RawInputModifiers.Shift, PhysicalKey.P, "p");
                main.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
                Window? FindPalette() => main.OwnedWindows.SingleOrDefault(window => window.IsVisible &&
                    window.GetVisualDescendants().OfType<TextBox>().Any(text => text.Name == "PaletteSearchBox"));
                WaitFor(() => FindPalette() is not null, "native Shift-primary-P opens the actual workspace palette");
                var palette = FindPalette()!;
                var input = palette.GetVisualDescendants().OfType<TextBox>().Single(text => text.Name == "PaletteSearchBox");
                var results = palette.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "PaletteResults");
                WaitFor(() => input.IsFocused, "the real palette query owns keyboard focus");

                Enter(relative);
                WaitFor(() => ProjectRow() is not null, "the trimmed local suffix ranks the intended real project result");
                Enter("theo");
                Require(ProjectRowData() is null, "the local account segment does not match the project row");
                Enter("users");
                Require(ProjectRowData() is null, "the home-directory prefix does not match the project row");

                Enter(relative);
                WaitFor(() => ProjectRow() is not null, "returning to the trimmed suffix mounts the same real project intent");
                var row = ProjectRow()!;
                Require(workspace.ActiveThread?.ThreadId == home.ThreadId && !workspace.IsSettingsOpen &&
                    store.ReadComposerDraft(home.ThreadId) == "Retain this draft" &&
                    store.GetThread(home.ThreadId)!.Turns.Count == 0 && store.ReadComposerQueue().Count == 0,
                    "querying leaves the active conversation, draft, settings, and queue unchanged");
                Console.WriteLine("W1093 native preflight: local project matches the relative suffix but not either home-prefix term; no result was opened.");
                var metadata = row.GetVisualDescendants().OfType<TextBlock>().Where(block =>
                    block.IsEffectivelyVisible && block.Bounds.Width > 0).Select(block => block.Text).ToArray();
                var help = AutomationProperties.GetHelpText(row) ?? "";
                Require(metadata.Any(text => HasExactPath(text)) && HasExactPath(help),
                    "W1093 red: the mounted project result displays the exact full local path without indexing the home prefix.");
                Console.WriteLine("W1093 native project path: full visible and accessible path; shortened searchable suffix only.");

                void Enter(string query)
                {
                    var previous = results.ItemsSource;
                    input.SelectAll();
                    palette.KeyTextInput(query);
                    WaitFor(() => input.IsFocused && input.Text == query && !ReferenceEquals(previous, results.ItemsSource),
                        "actual keyboard text replaces the palette query and reranks its list");
                }

                object? ProjectRowData() => results.Items.Cast<object>().SingleOrDefault(item =>
                    (string?)item.GetType().GetProperty("Label")?.GetValue(item) == title);

                ListBoxItem? ProjectRow() => ProjectRowData() is { } result
                    ? results.GetVisualDescendants().OfType<ListBoxItem>().SingleOrDefault(row =>
                        row.IsEffectivelyVisible && row.Bounds.Width > 0 && ReferenceEquals(row.DataContext, result))
                    : null;
            }
            finally
            {
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { fixture.Delete(recursive: true); }

        static bool HasExactPath(string? text) => text == full ||
            text?.EndsWith(" · " + full, StringComparison.Ordinal) == true;
    }
}
