using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarNewConversationProjectChoice()
    {
        Visit(withChoice: true);
        Visit(withChoice: false);

        static void Visit(bool withChoice)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            const string alpha = "alpha", beta = "beta";
            const string currentDraft = "Existing conversation stays untouched.";
            const string projectDraft = "Separate saved beta draft.";
            var root = Directory.CreateTempSubdirectory("lc-sidebar-new-project-choice-");
            try
            {
                var db = Path.Combine(root.FullName, "fixture.sqlite");
                using var store = new SqliteOrchestrationEngine(db);
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                store.WriteSetting("project.location:" + alpha, root.CreateSubdirectory(alpha).FullName);
                store.WriteSetting(ProjectConfiguration.SettingKey(alpha), new ProjectConfiguration { Pinned = true }.Serialize());
                var active = store.CreateThread(alpha, alpha, "Currently open", Selection);
                store.WriteComposerDraft(active.ThreadId, currentDraft);
                if (withChoice)
                {
                    store.WriteSetting("project.location:" + beta, root.CreateSubdirectory(beta).FullName);
                    store.CreateThread(beta, beta, "Other project owner", Selection);
                    Require(store.WriteProjectComposerDraft(beta, projectDraft, previousRevision: null) is not null,
                        "the actual local second project already owns its distinct start draft");
                }

                var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(active.ThreadId) };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                var window = new MainWindow { Width = 1250, Height = 820, DataContext = vm };
                window.Show();
                window.Activate();
                try
                {
                    var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                    var start = sidebar.FindControl<Button>("NewConversationButton")!;
                    var composer = window.FindControl<Composer>("ChatComposer")!;
                    var main = composer.FindControl<TextBox>("MessageInput")!;
                    WaitFor(() => start.IsEffectivelyVisible && start.IsEffectivelyEnabled &&
                        start.Bounds.Width > 0 && start.Bounds.Height > 0 && main.Text == currentDraft &&
                        vm.ActiveThread?.ThreadId == active.ThreadId &&
                        vm.NewThreadProjectOptions.Count(project => !project.IsRemote && !project.IsArchived) == (withChoice ? 2 : 1),
                        "actual sidebar starts with the expected eligible projects and exact current conversation draft");
                    if (withChoice)
                    {
                        Console.WriteLine("W1104 native preflight: actual sidebar New Conversation, two eligible local projects and an owned unchanged conversation draft.");
                        Click(window, start);
                        Window? dialog = null;
                        WaitFor(() => (dialog = Picker()) is not null,
                            "W1104 red: actual sidebar New Conversation with two eligible projects must open the direct project chooser.");
                        CheckDirect(dialog!);
                        RequireUnchanged();
                        dialog!.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                        if (dialog.IsVisible) dialog.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                        WaitFor(() => Picker() is null && window.IsActive, "real escape closes the direct picker and restores its owner window");
                        RequireUnchanged();

                        Click(window, start);
                        WaitFor(() => (dialog = Picker()) is not null, "actual sidebar button reopens its same direct local chooser");
                        var rows = CheckDirect(dialog!);
                        var selected = rows.GetVisualDescendants().OfType<ListBoxItem>().Single(row =>
                            row.IsEffectivelyVisible && Label(row.DataContext) == beta);
                        Point? hit = null;
                        WaitFor(() =>
                        {
                            if (selected.Bounds.Width <= 0 || selected.Bounds.Height <= 0) return false;
                            var point = Center(selected, dialog!);
                            if (dialog!.InputHitTest(point) is not Visual visual ||
                                (!ReferenceEquals(selected, visual) && !selected.IsVisualAncestorOf(visual))) return false;
                            hit = point;
                            return true;
                        }, "the exact second project row accepts a real physical pointer");
                        dialog!.MouseMove(hit!.Value);
                        dialog.MouseDown(hit.Value, MouseButton.Left);
                        dialog.MouseUp(hit.Value, MouseButton.Left);
                        WaitFor(() => Picker() is null && vm.ActiveThread is null && vm.IsProjectDraftOpen &&
                            vm.DraftProject?.Id == beta && main.Text == projectDraft,
                            "physical project selection opens exactly the beta start page and its own existing unsent draft");
                    }
                    else
                    {
                        Click(window, start);
                        WaitFor(() => vm.ActiveThread is null && vm.IsProjectDraftOpen && vm.DraftProject?.Id == alpha,
                            "with one eligible project the same physical button immediately enters the existing start page");
                        Require(Picker() is null, "the single-project route did not open a redundant chooser");
                    }
                    Require(store.ListThreads().Count == (withChoice ? 2 : 1) && store.ListThreads().All(item => item.Turns.Count == 0) &&
                        store.ReadComposerQueue().Count == 0 && store.ReadComposerDraft(active.ThreadId) == currentDraft &&
                        (!withChoice || store.ReadProjectComposerDraft(beta)?.Body == projectDraft),
                        "selection did not submit or create any thread and did not move either existing draft");
                    if (!withChoice)
                        Console.WriteLine("W1104 native sidebar New Conversation: two-project chooser, cancel preservation, exact physical choice and single direct start.");

                    Window? Picker() => window.OwnedWindows.SingleOrDefault(child => child.IsVisible &&
                        child.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "PaletteSearchBox"));

                    ListBox CheckDirect(Window popup)
                    {
                        var query = popup.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                        var results = popup.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "PaletteResults");
                        WaitFor(() => query.IsFocused && string.IsNullOrEmpty(query.Text) &&
                            results.Items.Cast<object>().Select(Label).SequenceEqual([alpha, beta]),
                            "direct picker enters project choices, not generic commands, with focused empty search");
                        return results;
                    }

                    void RequireUnchanged()
                    {
                        Require(vm.ActiveThread?.ThreadId == active.ThreadId && !vm.IsProjectDraftOpen &&
                            main.Text == currentDraft && store.ReadComposerDraft(active.ThreadId) == currentDraft &&
                            store.ReadProjectComposerDraft(beta)?.Body == projectDraft && store.ReadComposerQueue().Count == 0,
                            "opening/cancelling the chooser changes neither current thread nor independent durable drafts");
                    }

                    static string? Label(object? item) => item?.GetType().GetProperty("Label")?.GetValue(item) as string;
                }
                finally
                {
                    foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                    window.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }
            }
            finally { root.Delete(recursive: true); }
        }
    }
}
