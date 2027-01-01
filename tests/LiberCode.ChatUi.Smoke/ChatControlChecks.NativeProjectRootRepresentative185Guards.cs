using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // FINAL-only mounted native fallback guards for :185.
    // Only passive sidebar ProjectLabel: no repository lookup, project
    // discovery, default destination, configuration persistence or provider.
    internal static void NativeProjectRootRepresentative185Guards()
    {
        const string repository = "github.com/t3tools/t3code";
        const string checkoutRoot = "/work/workspace";
        var oldTool = (Id: "old-tool", Location: "/work/workspace/_archive/old-tool", Relative: "_archive/old-tool", Root: checkoutRoot, Archived: false);
        var app = (Id: "app-a", Location: "/work/workspace/app-a", Relative: "app-a", Root: checkoutRoot, Archived: false);
        var root = (Id: "workspace", Location: checkoutRoot, Relative: "", Root: checkoutRoot, Archived: false);
        var cloneRoot = (Id: "other-clone-root", Location: "/work/workspace-copy", Relative: "", Root: "/work/workspace-copy", Archived: false);
        var duplicateRoot = (Id: "duplicate-root", Location: checkoutRoot, Relative: "", Root: checkoutRoot, Archived: false);
        var archivedRoot = (Id: root.Id, Location: root.Location, Relative: root.Relative, Root: root.Root, Archived: true);

        // All cases use the existing first representative. A single root
        // belonging to another physical clone must not relabel these children;
        // duplicate roots of one checkout are ambiguous; archived root must
        // remain excluded by ordinary sidebar scope and group admission.
        Check("cross-clone", [oldTool, app, cloneRoot]);
        Check("duplicate-root", [oldTool, root, duplicateRoot]);
        Check("archived-root", [oldTool, app, archivedRoot]);
        Console.WriteLine("Native project root representative 185 guards accepted: actual cross-clone and duplicate-root labels retain original first representative; archived root remains absent and never relabels visible children; original owners unchanged.");

        void Check(string phase, (string Id, string Location, string Relative, string Root, bool Archived)[] registrations)
        {
            var engine = new InMemoryOrchestrationEngine();
            var initial = registrations.Select(spec =>
                engine.CreateThread(spec.Id, spec.Id, "Inert " + spec.Id + " conversation", Selection)).ToArray();
            var events = initial.ToDictionary(thread => thread.ThreadId, thread => engine.GetEvents(thread.ThreadId).ToArray());
            var vm = new MainWindowViewModel(engine, staticPreview: true);
            vm.Settings.StopProviderBackgroundRefresh();

            // The in-memory fixture's initial records have no project locations;
            // normal startup identity queries cannot inspect a checkout. Replace
            // only those temporary project option objects with exact synthetic
            // already-observed metadata in the frozen order. Don't register or
            // resolve these lexical paths, and don't create/change any file.
            // A custom monogram is supplied at construction so the mounted badge
            // never attempts to find a favicon at the synthetic location.
            var prior = vm.Projects.ToArray();
            Require(prior.Length == registrations.Length && prior.All(project => project.Location.Length == 0),
                "in-memory fixture starts with empty paths, not an inspected checkout");
            var options = registrations.Select(spec =>
                new ProjectOption(spec.Id, spec.Id, Environment.MachineName, spec.Location,
                    ProjectIconAppearance.FromProjectName(spec.Id),
                    new ProjectConfiguration { CheckoutGrouping = "repository", Archived = spec.Archived })
                {
                    CheckoutIdentity = new GitCheckoutIdentity(repository, spec.Relative, spec.Root)
                }).ToArray();
            var configs = options.Select(project => project.Configuration).ToArray();
            var identities = options.Select(project => project.CheckoutIdentity).ToArray();
            var icons = options.Select(project => project.Icon).ToArray();
            var threadRefs = vm.Threads.ToArray();
            var active = vm.ActiveThread;
            var rowOrder = vm.RecentThreads.Select(row => row.Thread.ThreadId).ToArray();
            var visibleRefs = threadRefs.Where(thread => registrations.Any(spec => spec.Id == thread.ProjectId && !spec.Archived)).ToArray();
            var expectedOrder = rowOrder.Where(id => visibleRefs.Any(thread => thread.ThreadId == id)).ToArray();
            vm.Projects.Clear();
            foreach (var option in options) vm.Projects.Add(option);
            // Existing display-only projection refresh, not a project or
            // conversation action. Clear the temporary batch pick immediately.
            vm.ToggleThreadSelection(threadRefs[0]);
            vm.ToggleThreadSelection(threadRefs[0]);

            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var window = new Window { Width = 380, Height = 830, Content = sidebar };
            try
            {
                window.Show();
                window.Activate();
                WaitFor(() => visibleRefs.All(thread => Label(thread) is { IsEffectivelyVisible: true, IsArrangeValid: true } label &&
                    label.Bounds.Width > 20 && label.Bounds.Height > 0 && label.Text is { Length: > 0 }),
                    "all real local sidebar row labels are laid out before checking the group name");

                var labels = new List<string>();
                foreach (var spec in registrations.Where(spec => !spec.Archived))
                {
                    var thread = threadRefs.Single(item => item.ProjectId == spec.Id);
                    var option = options.Single(item => item.Id == spec.Id);
                    var button = Row(thread);
                    var label = Label(thread);
                    Require(button is not null && button.DataContext is ThreadRow data && label is not null &&
                        ReferenceEquals(label.DataContext, data) && ReferenceEquals(data.Thread, thread) &&
                        ReferenceEquals(data.Project, option) && label.Text == data.ProjectLabel &&
                        label.IsEffectivelyVisible && label.IsArrangeValid &&
                        label.TranslatePoint(default, sidebar) is { X: >= 0, Y: >= 0 } origin &&
                        origin.X + label.Bounds.Width <= sidebar.Bounds.Width + .5 &&
                        origin.Y + label.Bounds.Height <= sidebar.Bounds.Height + .5 &&
                        ReferenceEquals(button.GetVisualDescendants().OfType<LiberCode.Controls.ProjectBadge>().Single().Appearance, option.Icon),
                        "actual label paints the projected text while the row and badge retain their own original project");
                    labels.Add(label!.Text!);
                }

                Require(vm.IsStaticPreview && !vm.IsImportedPreview && vm.Providers.Count == 0 &&
                    !vm.IsBatchSelection && ReferenceEquals(vm.ActiveThread, active) &&
                    vm.Projects.SequenceEqual(options) && vm.Threads.SequenceEqual(threadRefs) &&
                    vm.RecentThreads.Select(row => row.Thread.ThreadId).SequenceEqual(expectedOrder) &&
                    threadRefs.Where(thread => !visibleRefs.Contains(thread)).All(thread => Row(thread) is null) &&
                    options.All(project => !project.IsRemote && project.HasCustomIcon &&
                        project.GroupKey == "repository:" + repository) &&
                    options.Select(project => project.Location).SequenceEqual(registrations.Select(spec => spec.Location)) &&
                    options.Zip(configs).All(pair => ReferenceEquals(pair.First.Configuration, pair.Second)) &&
                    options.Zip(identities).All(pair => ReferenceEquals(pair.First.CheckoutIdentity, pair.Second)) &&
                    options.Zip(icons).All(pair => ReferenceEquals(pair.First.Icon, pair.Second)) &&
                    initial.All(original => ReferenceEquals(engine.GetThread(original.ThreadId), original) &&
                        engine.GetEvents(original.ThreadId).SequenceEqual(events[original.ThreadId])),
                    "local metadata, pin preferences, physical owners, source events, thread order and selection remain unchanged");

                Console.WriteLine($"Native project root representative 185 guard measured: phase={phase}; order={string.Join(",", options.Select(project => project.Id))}; visible-labels={string.Join(",", labels)}; visible-owners={visibleRefs.Length}; retained-source={threadRefs.Length}.");
                Require(labels.Count == visibleRefs.Length && labels.All(label => label == "old-tool"),
                    "ambiguous or unavailable repository root keeps the actual existing first representative: " + phase);
            }
            finally
            {
                window.Close();
                vm.CloseOrchestration();
            }

            Button? Row(ThreadRecord thread) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == thread.ThreadId);

            TextBlock? Label(ThreadRecord thread) => Row(thread)?.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(block =>
                block.IsEffectivelyVisible && block.Classes.Contains("muted") && Grid.GetColumn(block) == 2 &&
                block.FontSize == 12 && block.DataContext is ThreadRow row && row.Thread.ThreadId == thread.ThreadId);
        }
    }
}
