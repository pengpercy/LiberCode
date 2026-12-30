using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen work-log/presentation.test.ts:18: all seventeen exact public
    // synthetic thought strings and expected native live caption slices.
    // Existing mounted local presentation only; no provider, shell or network.
    internal static void NativeLiveThoughtFrozen18()
    {
        Require(OperatingSystem.IsLinux(), "Linux Headless native live-thought fixture only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var vectors = new (string Source, string Expected)[]
        {
            ("Use **bold**, ***both***, 这是**重点**内容 and **Read**/**Write**.",
                "Use bold, both, 这是重点内容 and Read/Write."),
            ("Use foo**bar**baz now.", "Use foobarbaz now."),
            ("Use **API**s, (**a note**) and **npm test**(ci) now.",
                "Use APIs, (a note) and npm test(ci) now."),
            ("Check **/usr/bin/** now.", "Check /usr/bin/ now."),
            ("Check **/usr/bin** now.", "Check /usr/bin now."),
            ("Check **/path with spaces/** now, then **/my dir/**.",
                "Check /path with spaces/ now, then /my dir/."),
            ("**Exploring apps/web/**\n\nI need to look at the rows.", "Exploring apps/web/"),
            ("Use **multiple\nlines** now.", "Use multiple lines now."),
            ("**Inspecting the repo\n\nCheck packages/**", "Inspecting the repo Check packages/**"),
            ("Compare **/*.ts, packages/**/src/**/*.ts, and dist/**.",
                "Compare **/*.ts, packages/**/src/**/*.ts, and dist/**."),
            ("Compare **/*.ts, **/foo/**, and dist/**, then verify **bold**/path and (a+b)**2 = 4.",
                "Compare **/*.ts, **/foo/**, and dist/**, then verify bold/path and (a+b)**2 = 4."),
            ("Ignore **\\node_modules and build\\** here.", "Ignore **\\node_modules and build\\** here."),
            ("Compute 2**3 = 8, (a+b)**(n-1), arr[i]**2, and 2 ** 3.",
                "Compute 2**3 = 8, (a+b)**(n-1), arr[i]**2, and 2 ** 3."),
            ("Square (a+b)**2 and (c)**(d), then f(**opts).", "Square (a+b)**2 and (c)**(d), then f(**opts)."),
            ("Redacted ****1234 here.", "Redacted ****1234 here."),
            ("Search `**/foo/**` and `2**3` next.", "Search **/foo/** and 2**3 next."),
            ("Check **the `**/*.ts` glob** in dist/** now.", "Check the **/*.ts glob in dist/** now."),
        };
        var frozenCopy = vectors.ToArray();
        var original = new ChatTurnRecord("frozen-live-thought-18", "Synthetic prompt", "", "Fixture", "Offline",
            "", Time, [], [], Execution: new(Selection, null, null));
        var live = new ChatTurnViewModel(original) { IsLive = true };
        var log = new TurnWorkLogView { DataContext = live };
        var window = new Window { Width = 1040, Height = 640, Content = log };
        var mismatches = new List<int>();
        var item = new TurnActivityItem("public-frozen-thought-18", ActivityKind.Reasoning,
            "Thought", "", Time, Lifecycle: TurnActivityLifecycle.Running);
        FrozenThought18Owner? owner = null;
        try
        {
            window.Show(); window.Activate(); Pump(160);
            typeof(ChatTurnViewModel).GetMethod("ConfigureLiveActivity", hidden)!.Invoke(live, ["Fixture"]);
            typeof(ChatTurnViewModel).GetMethod("ObserveLiveProviderOutput", hidden)!.Invoke(live, ["正在思考…"]);
            var set = typeof(ChatTurnViewModel).GetMethod("SetLiveActivities", hidden)!;
            for (var index = 0; index < vectors.Length; index++)
            {
                var (source, expected) = vectors[index];
                Update(source);
                var header = Header();
                var group = header.DataContext as TurnActivityGroupViewModel
                    ?? throw new InvalidOperationException("Missing actual live thought group.");
                var activity = live.VisibleActivities.Single();
                var currentOwner = owner ??= new FrozenThought18Owner(header, group, activity);
                Require(Owns(currentOwner) && !group.IsExpanded && group.HasLiveHeader &&
                    activity.Item.Kind == ActivityKind.Reasoning && activity.Item.Lifecycle == TurnActivityLifecycle.Running &&
                    activity.Item.Detail == source && activity.Item.Id == item.Id && !Bodies().Any(),
                    "same actual live group/row owns exact source before the folded caption observation");
                var caption = ActualCaption(header);
                Require(caption.Caption.Text == caption.Text && AutomationProperties.GetName(header) == caption.Text &&
                    group.HeaderLabel == caption.Text && NoRuns(caption),
                    "actual visible native caption text, accessible name and same live group agree without active or styled formula runs");
                var actual = caption.Text ?? throw new InvalidOperationException("Missing actual visible caption text.");
                if (actual != expected)
                {
                    mismatches.Add(index);
                    Console.WriteLine($"Native live thought 18 mismatch vector={index + 1}, expected={expected}, actual={actual}.");
                }

                // Physical representative disclosures exercise each distinct
                // group/source transition (mixed emphasis, heading, glob/code).
                if (index is 0 or 6 or 16)
                {
                    Press(header, "physical exact live reasoning group disclosure");
                    WaitFor(() => group.IsExpanded && Owns(currentOwner) &&
                        log.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                            button.Classes.Contains("workStep") && ReferenceEquals(button.DataContext, activity)),
                        "same live group mounts its exact owned reasoning row");
                    var step = log.GetVisualDescendants().OfType<Button>().Single(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("workStep") &&
                        ReferenceEquals(button.DataContext, activity));
                    Require(AutomationProperties.GetName(step) == actual && ActualCaption(step).Text == actual,
                        "the actual collapsed reasoning row and its live group present the same literal caption");
                    Press(step, "physical exact live reasoning row disclosure");
                    WaitFor(() => activity.IsExpanded && Bodies().Any(body => body.SourceText == source),
                        "same native reasoning row mounts original exact raw Markdown body");
                    Require(Bodies().Single().SourceText == source && activity.Item.Detail == source &&
                        Owns(currentOwner) && AutomationProperties.GetName(step) is ("Thinking" or "Thought" or "思考中" or "思考"),
                        "physical expansion displays exact unmodified source and the normal native reasoning status");
                    Press(step, "physical fold of same exact reasoning row");
                    WaitFor(() => !activity.IsExpanded && !Bodies().Any(), "same reasoning row retires expanded body");
                    Require(ActualCaption(step).Text == actual && AutomationProperties.GetName(step) == actual &&
                        activity.Item.Detail == source && Owns(currentOwner), "row fold restores actual previous visible caption without rewriting source");
                    Press(header, "physical fold of same exact live reasoning group");
                    WaitFor(() => !group.IsExpanded && Owns(currentOwner) && !Bodies().Any(), "same live group folds without remount");
                    Require(ActualCaption(header).Text == actual && AutomationProperties.GetName(header) == actual &&
                        activity.Item.Detail == source, "group fold restores actual previous caption and exact raw source");
                }
            }
            var same = owner ?? throw new InvalidOperationException("Missing actual reused live owner.");
            const string neutral = "Plain independent follow-up caption.";
            Update(neutral);
            Require(Owns(same) && ActualCaption(same.Header).Text == neutral &&
                AutomationProperties.GetName(same.Header) == neutral && same.Activity.Item.Detail == neutral,
                "same actual owner clears all stale Markdown caption content on neutral replacement");
            set.Invoke(live, [Array.Empty<TurnActivityItem>()]);
            WaitFor(() => live.VisibleActivities.Count == 0 && HeaderOrNull() is null && !Bodies().Any(),
                "actual empty live source retires prior native caption group and expanded body");
            Require(ReferenceEquals(live.Record, original) && original.Activities.Count == 0 &&
                vectors.SequenceEqual(frozenCopy), "all original synthetic vectors and immutable recorded turn source remain unchanged");
            Console.WriteLine("Native live thought 18 preflight: same actual live group/row owned all seventeen immutable sources; three physical disclosures and neutral/empty retirement.");
            if (mismatches.Count != 0)
                Console.WriteLine("Native live thought 18 caption diagnostic: mismatched frozen vector indices " +
                    string.Join(",", mismatches.Select(index => index + 1)) + ".");
            Require(mismatches.Count == 0,
                "all seventeen exact frozen thought strings preserve literal asterisks and strip only intended bold in actual live caption");
            Console.WriteLine("Native live thought 18 accepted: all seventeen exact mounted native live captions and preserved physical source disclosures.");

            void Update(string source)
            {
                set.Invoke(live, [new[] { item with { Detail = source } }]);
                WaitFor(() => live.VisibleActivities.Count == 1 &&
                    live.VisibleActivities[0].Item.Detail == source && HeaderOrNull() is not null,
                    "exact native live source update is mounted");
                Pump(110);
            }
            bool Owns(FrozenThought18Owner current) => window.IsActive && live.IsLive &&
                ReferenceEquals(log.DataContext, live) && ReferenceEquals(current.Header, HeaderOrNull()) &&
                ReferenceEquals(current.Header.DataContext, current.Group) &&
                current.Group.Entries.Count == 1 && ReferenceEquals(current.Group.Entries[0], current.Activity) &&
                live.VisibleActivities.Count == 1 && ReferenceEquals(live.VisibleActivities[0], current.Activity) &&
                ReferenceEquals(TopLevel.GetTopLevel(current.Header), window);
            Button Header() => HeaderOrNull() ?? throw new InvalidOperationException("Missing actual mounted live work header.");
            Button? HeaderOrNull() => log.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader") && button.Bounds.Height > 0);
            static WorkCaption ActualCaption(Button button) => button.GetVisualDescendants().OfType<WorkCaption>()
                .Single(caption => caption.IsEffectivelyVisible && caption.Bounds.Width > 0 && caption.Bounds.Height > 0);
            static bool NoRuns(WorkCaption caption) => !(caption.Inlines?.OfType<Run>().Any() ?? false);
            IEnumerable<MarkdownBody> Bodies() => log.GetVisualDescendants().OfType<MarkdownBody>()
                .Where(body => body.IsEffectivelyVisible);
            void Press(Button button, string reason)
            {
                button.BringIntoView(); Pump(80);
                var point = Center(button, window);
                Require(window.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)), reason + " exact owned physical hit");
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                Pump(250);
            }
        }
        finally { window.Close(); }
    }

    private sealed record FrozenThought18Owner(Button Header, TurnActivityGroupViewModel Group, TurnActivityViewModel Activity);
}
