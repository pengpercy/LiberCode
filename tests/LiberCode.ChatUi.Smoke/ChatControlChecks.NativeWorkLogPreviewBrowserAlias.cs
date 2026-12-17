using Avalonia;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeWorkLogPreviewBrowserAlias(bool dark)
    {
        const string first = "mcp__t3-code__preview_click";
        const string second = "T3-code.preview_click";
        const string near = "T3-code.preview_click_extra";
        const string detail = "Synthetic recorded outcome.";
        const string expected = "Clicking in the preview browser";
        var uiText = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var setLanguage = uiText.GetMethod("SetLanguage", BindingFlags.Public | BindingFlags.Static)!;
        var previousLanguage = (string)uiText.GetProperty("LanguagePreference",
            BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        setLanguage.Invoke(null, ["English"]);
        try
        {
            TurnActivityItem[] activities = [Recorded("preview-alias-a", first),
                Recorded("preview-alias-b", second), Recorded("preview-alias-near", near)];
            var record = new ChatTurnRecord("preview-alias-turn", "Request", "Answer",
                "Fixture", "Offline", "", Time, activities, [], Execution: new(Selection, null, null),
                WorkLog: MakeWork(0));
            var vm = new ChatTurnViewModel(record);
            var work = new TurnWorkLogView { DataContext = vm };
            var window = new Window { Width = 800, Height = 690, Content = new StackPanel { Children = { work } },
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
            window.Show();
            window.Activate();
            try
            {
                var heading = work.FindControl<Button>("TurnWorkHeader")!;
                if (!vm.ShowWorkDetails)
                {
                    WaitFor(() => HitReady(heading), "the native recorded work disclosure is mounted and hittable");
                    Click(window, heading);
                }
                WaitFor(() => Step(activities[0]) is not null || Group() is not null,
                    "real disclosure mounts the group or its work rows");
                if (Group() is { DataContext: TurnActivityGroupViewModel { IsExpanded: false } } collapsed)
                {
                    WaitFor(() => HitReady(collapsed), "the mounted work group is hittable");
                    Click(window, collapsed);
                }
                WaitFor(() => activities.All(item => Step(item) is { } step && Caption(step) is not null &&
                    Glyph(step) is not null), "three native activity rows are mounted with real captions and glyphs");

                var a = Step(activities[0])!;
                var b = Step(activities[1])!;
                var n = Step(activities[2])!;
                Require(Caption(n)?.Caption.Text == near && Glyph(n)?.IconKey == "WorkWrenchIcon",
                    "a near-match still displays the untouched title and generic tool glyph");
                WaitFor(() => HitReady(a), "the exact first recorded activity row is hittable");
                Click(window, a);
                WaitFor(() => a.DataContext is TurnActivityViewModel { ShowActivityDetails: true } &&
                    work.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                        body.IsEffectivelyVisible && body.SourceText == detail),
                    "clicking the actual work step opens only its inert already recorded detail");
                Require(activities.All(item => Step(item)?.DataContext is TurnActivityViewModel row &&
                    row.Item == item && row.Item.Detail == detail) &&
                    record.Activities.Select(item => item.Title).SequenceEqual([first, second, near]),
                    "recorded aliases and inert detail remain exact; no tool or browser is connected");
                // Expanding the first row can recycle other rows. Read the live namescopes.
                WaitFor(() => Step(activities[0]) is { } left && Step(activities[1]) is { } right &&
                    Caption(left) is not null && Caption(right) is not null && Glyph(left) is not null &&
                    Glyph(right) is not null, "both exact alias rows are realized after expanding recorded detail");
                a = Step(activities[0])!;
                b = Step(activities[1])!;
                Console.WriteLine($"W1091 mounted controls: exact A=[{Caption(a)?.Caption.Text}|{Caption(a)?.Text}|{Glyph(a)?.IconKey}], exact B=[{Caption(b)?.Caption.Text}|{Caption(b)?.Text}|{Glyph(b)?.IconKey}], near=[{Caption(n)?.Caption.Text}|{Caption(n)?.Text}|{Glyph(n)?.IconKey}].");

                var sameSpellingCommand = new TurnActivityViewModel(new("preview-alias-command", ActivityKind.Command,
                    second, detail, Time, Lifecycle: TurnActivityLifecycle.Completed), null);
                Require(sameSpellingCommand.RowLabel == second && sameSpellingCommand.Icon == "WorkTerminalIcon",
                    "a command sharing the exact spelling keeps its ordinary caption and command glyph");

                Console.WriteLine("W1091 native preflight: opened recorded work and inert detail; two exact aliases and one near-match are mounted without changing the recorded values.");
                Console.WriteLine($"W1091 mounted: ({Caption(a)?.Text}, {Glyph(a)?.IconKey}); ({Caption(b)?.Text}, {Glyph(b)?.IconKey}).");
                Require(Caption(a)?.Caption.Text == expected && Glyph(a)?.IconKey == "GlobeIcon" &&
                    Caption(b)?.Caption.Text == expected && Glyph(b)?.IconKey == "GlobeIcon",
                    "W1091 red: both exact preview-click aliases must show the browser-action caption and browser glyph.");
                Console.WriteLine("W1091 native work-log preview aliases: exact rendered caption and icon; near-match and recorded payload unchanged.");

                bool HitReady(Button button) => window.IsActive && button.IsEffectivelyVisible &&
                    button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                    window.InputHitTest(Center(button, window)) is Visual hit &&
                    (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit));

                Button? Group() => work.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("workGroupHeader"));

                Button? Step(TurnActivityItem item) => work.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("workStep") &&
                    button.DataContext is TurnActivityViewModel row && row.Item.Id == item.Id);
            }
            finally { window.Close(); }
        }
        finally { setLanguage.Invoke(null, [previousLanguage]); }

        TurnActivityItem Recorded(string id, string title) =>
            new(id, ActivityKind.Tool, title, detail, Time, Lifecycle: TurnActivityLifecycle.Completed);

        static WorkCaption? Caption(Button row) => row.GetVisualDescendants().OfType<WorkCaption>()
            .SingleOrDefault(text => text.IsEffectivelyVisible);
        static SymbolIcon? Glyph(Button row) => row.GetVisualDescendants().OfType<SymbolIcon>()
            .SingleOrDefault(icon => icon.IsEffectivelyVisible && icon.Width == 13);
    }
}
