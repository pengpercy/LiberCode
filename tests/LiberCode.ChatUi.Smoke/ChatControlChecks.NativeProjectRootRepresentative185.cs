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
    // Frozen projectGrouping.test.ts:185 local root-last and no-root cases.
    // Only passive sidebar ProjectLabel: no repository lookup, project
    // discovery, default destination, configuration persistence or provider.
    internal static void NativeProjectRootRepresentative185()
    {
        const string repository = "github.com/t3tools/t3code";
        const string checkoutRoot = "/work/workspace";
        var oldTool = (Id: "old-tool", Location: "/work/workspace/_archive/old-tool", Relative: "_archive/old-tool", Pinned: false);
        var app = (Id: "app-a", Location: "/work/workspace/app-a", Relative: "app-a", Pinned: false);
        var root = (Id: "workspace", Location: "/work/workspace", Relative: "", Pinned: false);

        // Independent native controls first, including the existing pin
        // priority which the new label-only correction must not alter.
        Check("no-root", [oldTool, app], "old-tool", control: true);
        Check("root-first", [root, oldTool, app], "workspace", control: true);
        Check("pinned-child", [root, (oldTool.Id, oldTool.Location, oldTool.Relative, true), app],
            "old-tool", control: true);

        // Exact first assertion of the frozen :185: child, child, root.
        Check("root-last", [oldTool, app, root], "workspace", control: false);
        Console.WriteLine("Native project root representative 185 accepted: exact local root-last group paints its root name on every actual row; owner and source records unchanged.");

        void Check(string phase, (string Id, string Location, string Relative, bool Pinned)[] registrations,
            string expected, bool control)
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
                    new ProjectConfiguration { CheckoutGrouping = "repository", Pinned = spec.Pinned })
                {
                    CheckoutIdentity = new GitCheckoutIdentity(repository, spec.Relative, checkoutRoot)
                }).ToArray();
            var configs = options.Select(project => project.Configuration).ToArray();
            var identities = options.Select(project => project.CheckoutIdentity).ToArray();
            var icons = options.Select(project => project.Icon).ToArray();
            var threadRefs = vm.Threads.ToArray();
            var active = vm.ActiveThread;
            var rowOrder = vm.RecentThreads.Select(row => row.Thread.ThreadId).ToArray();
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
                WaitFor(() => threadRefs.All(thread => Label(thread) is { IsEffectivelyVisible: true, IsArrangeValid: true } label &&
                    label.Bounds.Width > 20 && label.Bounds.Height > 0 && label.Text is { Length: > 0 }),
                    "all real local sidebar row labels are laid out before checking the group name");

                var labels = new List<string>();
                foreach (var spec in registrations)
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
                    vm.RecentThreads.Select(row => row.Thread.ThreadId).SequenceEqual(rowOrder) &&
                    options.All(project => !project.IsRemote && !project.IsArchived && project.HasCustomIcon &&
                        project.GroupKey == "repository:" + repository) &&
                    options.Select(project => project.Location).SequenceEqual(registrations.Select(spec => spec.Location)) &&
                    options.Zip(configs).All(pair => ReferenceEquals(pair.First.Configuration, pair.Second)) &&
                    options.Zip(identities).All(pair => ReferenceEquals(pair.First.CheckoutIdentity, pair.Second)) &&
                    options.Zip(icons).All(pair => ReferenceEquals(pair.First.Icon, pair.Second)) &&
                    initial.All(original => ReferenceEquals(engine.GetThread(original.ThreadId), original) &&
                        engine.GetEvents(original.ThreadId).SequenceEqual(events[original.ThreadId])),
                    "local metadata, pin preferences, physical owners, source events, thread order and selection remain unchanged");

                Console.WriteLine($"Native project root representative 185 measured: phase={phase}; order={string.Join(",", options.Select(project => project.Id))}; row-labels={string.Join(",", labels)}; exact distinct local owners={options.Length}; source unchanged.");
                var correct = labels.All(label => label == expected);
                if (control)
                    Require(correct, "existing native no-root/root-first/pinned-tier label control remains unchanged: " + phase);
                else if (!correct && labels.All(label => label == "old-tool"))
                    Console.WriteLine("Native project root representative 185 old outcome: child-first repository rows show the child name instead of the exact available root name;");
                Require(correct, "Native project root representative 185 regression: every local repository row must display the existing root name when it was registered last.");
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
