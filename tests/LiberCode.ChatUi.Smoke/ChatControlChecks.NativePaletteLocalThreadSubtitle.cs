using System.Globalization;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteLocalThreadSubtitle()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string title = "Duplicate investigation 8392";
        const string firstName = "Atlas";
        const string secondName = "Birch";
        var root = Directory.CreateTempSubdirectory("lc-palette-local-subtitle-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "desktop.db"));
            store.WriteSetting("project.location:atlas", root.CreateSubdirectory("atlas").FullName);
            store.WriteSetting("project.location:birch", root.CreateSubdirectory("birch").FullName);
            // Exactly the reserved scratch checkout layout and local persisted token.
            var token = Guid.NewGuid().ToString("N");
            store.WriteSetting("desktop.scratch-directory-id", token);
            store.WriteSetting("project.location:" + ScratchProjectIdentity.Id,
                root.CreateSubdirectory("scratch-" + token).FullName);
            var first = store.CreateThread("atlas", firstName, title, Selection);
            var second = store.CreateThread("birch", secondName, title, Selection);
            var scratch = store.CreateThread(ScratchProjectIdentity.Id, "无项目", title, Selection);
            store.WriteComposerDraft(first.ThreadId, "First retained draft");
            store.WriteComposerDraft(second.ThreadId, "Second retained draft");
            store.WriteComposerDraft(scratch.ThreadId, "Scratch retained draft");
            var workspace = new MainWindowViewModel(store) { ActiveThread = first };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var main = new MainWindow { Width = 1120, Height = 780, DataContext = workspace };
            main.Show();
            main.Activate();
            try
            {
                WaitFor(() => main.IsActive && main.Bounds.Width > 0, "actual main window active");
                Require(workspace.Projects.Any(p => p.Id == "atlas" && p.Name == firstName && !p.IsRemote && !p.IsArchived) &&
                    workspace.Projects.Any(p => p.Id == "birch" && p.Name == secondName && !p.IsRemote && !p.IsArchived) &&
                    workspace.Projects.Any(p => p.Id == ScratchProjectIdentity.Id && !p.IsRemote && !p.IsArchived) &&
                    workspace.ActiveThread?.ThreadId == first.ThreadId && Unchanged(),
                    "three exact published local thread records, independent registered local project identities and reserved scratch, three unchanged drafts");
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                main.KeyPress(Key.P, primary | RawInputModifiers.Shift, PhysicalKey.P, "p");
                main.KeyRelease(Key.P, RawInputModifiers.None, PhysicalKey.P, "p");
                Window? FindPalette() => main.OwnedWindows.SingleOrDefault(window => window.IsVisible &&
                    window.GetVisualDescendants().OfType<TextBox>().Any(text => text.Name == "PaletteSearchBox"));
                WaitFor(() => FindPalette() is not null, "physical Shift-primary-P opens actual native command palette");
                var palette = FindPalette()!;
                var input = palette.GetVisualDescendants().OfType<TextBox>().Single(text => text.Name == "PaletteSearchBox");
                var results = palette.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "PaletteResults");
                WaitFor(() => input.IsFocused, "actual native palette query owns keyboard focus");
                input.SelectAll();
                palette.KeyTextInput(title);
                WaitFor(() => input.Text == title && input.IsFocused &&
                    Row(first.ThreadId) is not null && Row(second.ThreadId) is not null && Row(scratch.ThreadId) is not null,
                    "same physical title query mounts three distinct local thread result identities");
                var firstRow = Row(first.ThreadId)!;
                var secondRow = Row(second.ThreadId)!;
                var scratchRow = Row(scratch.ThreadId)!;
                Require(firstRow != secondRow && firstRow != scratchRow && secondRow != scratchRow &&
                    new[] { firstRow, secondRow, scratchRow }.All(row => AutomationProperties.GetName(row) == title) &&
                    ThreadRows().Count() == 3 && Unchanged(), "three real same-title rows, no other thread result or destination mutation");
                Console.WriteLine("native palette local subtitle preflight: physical exact title query mounts two distinct ordinary local projects and reserved scratch with identical titles; drafts/history/queue unchanged");
                if (!Subtitle(firstRow, firstName) || !Subtitle(secondRow, secondName) || !Subtitle(scratchRow, null))
                    throw new InvalidOperationException("native palette local subtitle red: mounted identical-title rows lack their distinct local project/device subtitle");

                var pseudo = workspace.Projects.Single(p => p.Id == ScratchProjectIdentity.Id).Name;
                Query(pseudo);
                Require(RowData(scratch.ThreadId) is null, "scratch project display label does not become a search keyword");
                Query(firstName);
                WaitFor(() => Row(first.ThreadId) is not null, "actual existing metadata search retains intended project thread");
                Require(RowData(second.ThreadId) is null && RowData(scratch.ThreadId) is null,
                    "visible context does not mix other project or scratch keywords");
                Query(title);
                WaitFor(() => Row(first.ThreadId) is not null && Row(second.ThreadId) is not null && Row(scratch.ThreadId) is not null,
                    "returning to same title mounts all current identities");
                Require(Subtitle(Row(first.ThreadId)!, firstName) && Subtitle(Row(second.ThreadId)!, secondName) &&
                    Subtitle(Row(scratch.ThreadId)!, null) && Unchanged(), "returned actual local context still exact and no record selected");
                palette.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                WaitFor(() => !palette.IsVisible, "physical Escape closes actual palette");
                Require(workspace.ActiveThread?.ThreadId == first.ThreadId && Unchanged(), "closing only returns to original conversation and preserves all drafts/history");
                Console.WriteLine("native palette local subtitle accepted: actual visible and accessible exact local project/device context disambiguates identical titles, scratch device only, search/actions unchanged");

                bool Unchanged() =>
                    workspace.ActiveThread?.ThreadId == first.ThreadId &&
                    store.ListThreads().Count == 3 && store.ListThreads().All(thread => thread.Turns.Count == 0 && thread.Title == title) &&
                    store.ReadComposerDraft(first.ThreadId) == "First retained draft" &&
                    store.ReadComposerDraft(second.ThreadId) == "Second retained draft" &&
                    store.ReadComposerDraft(scratch.ThreadId) == "Scratch retained draft" &&
                    store.ReadComposerQueue().Count == 0;

                IEnumerable<object> ThreadRows() => results.Items.Cast<object>().Where(item => ThreadId(item) is not null);
                static string? ThreadId(object item) => item.GetType().GetProperty("ThreadId", BindingFlags.Instance |
                    BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(item) as string;
                object? RowData(string id) => ThreadRows().SingleOrDefault(item => ThreadId(item) == id);
                ListBoxItem? Row(string id) => RowData(id) is { } data ? results.GetVisualDescendants().OfType<ListBoxItem>()
                    .SingleOrDefault(row => row.IsEffectivelyVisible && row.Bounds.Width > 0 && ReferenceEquals(row.DataContext, data)) : null;

                static bool Subtitle(ListBoxItem row, string? project)
                {
                    // Require the actual mounted visible text *and* accessible help,
                    // not merely metadata in ItemsSource. The local environment is
                    // a presentation label, not a remote host or route.
                    var blocks = row.GetVisualDescendants().OfType<TextBlock>()
                        .Where(block => block.IsEffectivelyVisible && block.Bounds.Width > 0).ToArray();
                    var help = AutomationProperties.GetHelpText(row) ?? "";
                    return new[] { "本机", "Local" }.Any(local =>
                    {
                        var detail = project is null ? local : project + " · " + local;
                        return blocks.Any(block => block.Text is { } text &&
                            (text == detail || text.EndsWith(" · " + detail, StringComparison.Ordinal)) &&
                            block.Bounds.Width + 1 >= new FormattedText(text, CultureInfo.CurrentCulture,
                                block.FlowDirection, new Typeface(block.FontFamily, block.FontStyle, block.FontWeight,
                                    block.FontStretch), block.FontSize, block.Foreground ?? Brushes.Black)
                                .WidthIncludingTrailingWhitespace) &&
                            (help == detail || help.EndsWith(" · " + detail, StringComparison.Ordinal));
                    });
                }

                void Query(string query)
                {
                    var previous = results.ItemsSource;
                    input.SelectAll();
                    palette.KeyTextInput(query);
                    WaitFor(() => input.IsFocused && input.Text == query && !ReferenceEquals(previous, results.ItemsSource),
                        "physical keyboard text replaces the current query and reranks the list");
                }
            }
            finally
            {
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
