using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTimelineRtlProse()
    {
        // Frozen textDirection examples; this is a native transcript, not editable rich text.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-timeline-rtl-fixture";
        const string mixedRtl = "StrictMode: يعيد الـ render مرتين في التطوير";
        const string mixedLtr = "translate the label مرحبا for the login screen";
        const string neutral = "123 ?";
        const string literal = "// احسب مجموع القيم هنا";
        const string assistant = "اكتب الدالة\n\n```text\n" + literal + "\n```\n\nثم اختبرها";
        const string assistantLead = "اكتب الدالة";
        const string assistantTail = "ثم اختبرها";
        var folder = Directory.CreateTempSubdirectory("lc-native-timeline-rtl-");
        try
        {
            var database = Path.Combine(folder.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, folder.FullName);
            var thread = store.CreateThread(project, "Fixture", "Mixed language conversation", Selection);
            var rtlTurn = store.AppendTurn(thread.ThreadId, mixedRtl, assistant, Selection);
            var ltrTurn = store.AppendTurn(thread.ThreadId, mixedLtr, "Ordinary other response", Selection);
            var neutralTurn = store.AppendTurn(thread.ThreadId, neutral, "Neutral neighboring response", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId), IsSidebarOpen = true, IsRightPanelOpen = false };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1190, Height = 1050, DataContext = vm, FlowDirection = FlowDirection.LeftToRight };
            try
            {
                window.Show();
                window.Activate();
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                MarkdownBody? Source() => timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(body =>
                    body.IsEffectivelyVisible && body.SourceText == assistant && body.Turn?.Record.TurnId == rtlTurn.TurnId);
                FindTextBlock? User(string text) => timeline.GetVisualDescendants().OfType<FindTextBlock>()
                    .SingleOrDefault(block => block.IsEffectivelyVisible && block.Classes.Contains("sentMessageProse") && block.ChatPlainText == text);
                FindTextBlock? Prose(MarkdownBody body, string text) => body.GetVisualDescendants().OfType<FindTextBlock>()
                    .SingleOrDefault(block => block.IsEffectivelyVisible && block.Classes.Contains("markdownProse") &&
                        (block.Text == text || block.Inlines?.Text == text));
                WaitFor(() => window.IsActive && User(mixedRtl) is { Bounds.Width: > 0 } &&
                    User(mixedLtr) is { Bounds.Width: > 0 } && User(neutral) is { Bounds.Width: > 0 } &&
                    Source() is { IsEffectivelyVisible: true } body && Prose(body, assistantLead) is not null &&
                    Prose(body, assistantTail) is not null && body.GetVisualDescendants().OfType<FindTextBlock>()
                        .Any(block => block.IsEffectivelyVisible && block.Classes.Contains("markdownCodeText")),
                    "the actual native timeline realizes the exact three saved authored rows and both prose blocks around the literal fence");
                var rtl = User(mixedRtl)!;
                var ltr = User(mixedLtr)!;
                var ordinary = User(neutral)!;
                var source = Source()!;
                var lead = Prose(source, assistantLead)!;
                var tail = Prose(source, assistantTail)!;
                var fence = source.GetVisualDescendants().OfType<FindTextBlock>().Single(block =>
                    block.IsEffectivelyVisible && block.Classes.Contains("markdownCodeText"));
                var rtlBubble = Bubble(rtl);
                var ltrBubble = Bubble(ltr);
                Require(reader.GetThread(thread.ThreadId) is { Turns.Count: 3 } existing &&
                    existing.Turns.Any(turn => turn.TurnId == rtlTurn.TurnId && turn.UserMessage == mixedRtl) &&
                    existing.Turns.Any(turn => turn.TurnId == ltrTurn.TurnId && turn.UserMessage == mixedLtr) &&
                    existing.Turns.Any(turn => turn.TurnId == neutralTurn.TurnId && turn.UserMessage == neutral) &&
                    rtlBubble.IsVisualAncestorOf(rtl) && ltrBubble.IsVisualAncestorOf(ltr) &&
                    ValidLayout(rtl, 0) && ValidLayout(ltr, 0) && ValidLayout(lead, 0) && ValidLayout(tail, 0) &&
                    (fence.Text == literal || fence.Inlines?.Text == literal),
                    "raw messages are intact and each mounted text run has a real layout rectangle before direction is asserted");
                Console.WriteLine("Native timeline RTL preflight: exact mixed, neutral and fenced transcript rows are mounted with native glyph layouts.");

                Require(rtl.FlowDirection == FlowDirection.RightToLeft && ltr.FlowDirection == FlowDirection.LeftToRight,
                    "W1184 red: actual mixed transcript prose needs content direction without changing its neighboring row");
                Require(lead.FlowDirection == FlowDirection.RightToLeft && tail.FlowDirection == FlowDirection.RightToLeft &&
                    fence.FlowDirection == FlowDirection.LeftToRight && ordinary.FlowDirection == FlowDirection.LeftToRight &&
                    rtlBubble.FlowDirection == FlowDirection.LeftToRight && ltrBubble.FlowDirection == FlowDirection.LeftToRight &&
                    sidebar.FlowDirection == FlowDirection.LeftToRight && composer.FlowDirection == FlowDirection.LeftToRight &&
                    input.FlowDirection == FlowDirection.LeftToRight,
                    "authored and assistant prose can each be RTL; neutral text, fences, bubble placement and sibling controls stay LTR");

                var strictS = rtl.TextLayout.HitTestTextPosition(0);
                var strictT = rtl.TextLayout.HitTestTextPosition(1);
                var plainT = ltr.TextLayout.HitTestTextPosition(0);
                var plainR = ltr.TextLayout.HitTestTextPosition(1);
                Require(strictS.Center.X < strictT.Center.X && plainT.Center.X < plainR.Center.X &&
                    Math.Abs(strictS.Center.Y - strictT.Center.Y) < 1 && Math.Abs(plainT.Center.Y - plainR.Center.Y) < 1,
                    "both actual laid-out Latin words still advance left to right within their mixed, independently directed rows");
                // Exercise the same mounted control under a recycled neutral value.
                rtl.ChatPlainText = neutral;
                Require(rtl.FlowDirection == FlowDirection.LeftToRight,
                    "neutral reuse restores inherited direction rather than leaking the previous paragraph");
                rtl.FlowDirection = FlowDirection.LeftToRight;
                rtl.ChatPlainText = mixedRtl;
                Require(rtl.FlowDirection == FlowDirection.LeftToRight,
                    "explicit local direction has precedence over the automatic style");
                rtl.ClearValue(Visual.FlowDirectionProperty);
                Require(rtl.FlowDirection == FlowDirection.RightToLeft,
                    "clearing only the explicit setting reveals the still-current automatic direction");
                Require(reader.GetThread(thread.ThreadId)!.Turns.Count == 3 && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    reader.ReadComposerQueue().Count == 0 && string.IsNullOrEmpty(reader.ReadComposerDraft(thread.ThreadId)),
                    "reading mixed-script text sends nothing and never mutates the ordinary draft");
                Console.WriteLine("Native timeline RTL accepted: mixed authored prose, Latin glyph order, assistant prose and neutral/fence/chrome isolation.");

                bool ValidLayout(FindTextBlock block, int offset)
                {
                    var hit = block.TextLayout.HitTestTextPosition(offset);
                    return block.TextLayout.TextLines.Count > 0 && hit.Height > 0 &&
                        block.TranslatePoint(new Point(block.Padding.Left + hit.Center.X, block.Padding.Top + hit.Center.Y), window)
                            is { } projected && double.IsFinite(projected.X) && double.IsFinite(projected.Y);
                }

                static Border Bubble(FindTextBlock block) => block.GetVisualAncestors().OfType<Border>()
                    .First(border => border.Name == "SearchUserMessage");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
