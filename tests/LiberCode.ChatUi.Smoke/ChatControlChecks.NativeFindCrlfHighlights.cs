using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFindCrlfHighlights()
    {
        const string raw = "first\r\nneedle";
        const string phrase = "first needle";
        var fixture = Directory.CreateTempSubdirectory("lc-authored-crlf-find-");
        using var engine = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "history.sqlite"));
        var thread = engine.CreateThread("fixture", "Fixture", "Visible CRLF", Selection);
        engine.AppendTurn(thread.ThreadId, raw, "A plain assistant reply.", Selection);
        var workspace = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(workspace.Settings, null);
        var timeline = new MessagesTimeline { DataContext = workspace };
        var history = new Window { Width = 850, Height = 590, Content = timeline };
        history.Show();
        try
        {
            WaitFor(() => Authored() is not null, "actual persisted user message is mounted in native timeline");
            workspace.OpenThreadFindCommand.Execute(null);
            var input = timeline.FindControl<TextBox>("ThreadFindField")!;
            WaitFor(() => input.IsEffectivelyVisible && input.IsFocused,
                "native thread Find opens and focuses its actual bound query field");
            input.Text = "needle";
            WaitFor(() => !workspace.IsThreadFindPending && workspace.ThreadFindCount == "1/1" &&
                Authored()?.FindQuery == "needle", "existing coordinator finds the exact post-CRLF suffix");
            Require(Spans(Authored()!).SequenceEqual(new[] { (7, 6) }) &&
                (Authored()!.Text ?? Authored()!.Inlines?.Text) == raw,
                "actual displayed suffix retains the original raw offset after both CRLF code units");
            input.Text = phrase;
            WaitFor(() => workspace.ThreadFindQuery == phrase && !workspace.IsThreadFindPending &&
                workspace.ThreadFindCount is "0/0" or "1/1", "new native phrase query settles through its coordinator");
            var marked = Authored()!;
            var whole = Spans(marked);
            Require(workspace.ThreadFindCount == "1/1" && marked.FindQuery == phrase &&
                whole.SequenceEqual(new[] { (0, 13) }) && (marked.Text ?? marked.Inlines?.Text) == raw,
                "W1044 red: a same-block space query must highlight the complete original CRLF phrase.");
            workspace.CloseThreadFindCommand.Execute(null);
            WaitFor(() => !input.IsEffectivelyVisible && workspace.ThreadFindCount == "" &&
                string.IsNullOrEmpty(Authored()?.FindQuery), "closing actual thread Find clears only the highlight");
            Require(engine.GetThread(thread.ThreadId)!.Turns is [{ UserMessage: raw }],
                "the actual persisted raw CRLF message and turn are untouched");

            FindTextBlock? Authored() => timeline.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(block =>
                block.ChatPlainText == raw && block.IsAttachedToVisualTree() && block.IsEffectivelyVisible);
        }
        finally
        {
            history.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(workspace, null);
            engine.Dispose();
            fixture.Delete(recursive: true);
        }

        var authored = new FindTextBlock { ChatPlainText = raw };
        var literal = new FindTextBlock { Text = raw };
        var separateFirst = new FindTextBlock { ChatPlainText = "first" };
        var separateLast = new FindTextBlock { ChatPlainText = "needle" };
        var panel = new StackPanel { Children = { authored, literal, separateFirst, separateLast } };
        var window = new Window { Width = 460, Height = 280, Content = panel };
        window.Show();
        try
        {
            WaitFor(() => authored.IsAttachedToVisualTree() && authored.Bounds.Width > 0 &&
                authored.Bounds.Height > 0, "actual native authored message has mounted text layout");
            var match = Find(authored, "needle");
            var displayed = authored.Text ?? authored.Inlines?.Text;
            Require(match.SequenceEqual(new[] { (7, 6) }) && displayed == raw &&
                displayed?.Substring(match[0].Offset, match[0].Length) == "needle",
                "native visible suffix retains its exact raw offset after both CRLF units");
            var combined = Find(authored, phrase);
            Require(combined.SequenceEqual(new[] { (0, 13) }) &&
                displayed?.Substring(combined[0].Offset, combined[0].Length) == raw,
                "the isolated native renderer also paints the complete original CRLF phrase.");
            Require(Find(literal, phrase).Length == 0 && Find(literal, "needle").SequenceEqual(new[] { (7, 6) }) &&
                literal.Text == raw,
                "ordinary chat space folding never leaks into the literal native renderer");
            Require(Find(separateFirst, phrase).Length == 0 && Find(separateLast, phrase).Length == 0 &&
                Find(separateLast, "needle").SequenceEqual(new[] { (0, 6) }),
                "two physically separate rendered blocks cannot become one synthetic phrase range");
            Require(Find(authored, "").Length == 0 && Find(authored, "needle").SequenceEqual(new[] { (7, 6) }) &&
                authored.ChatPlainText == raw && (authored.Text ?? authored.Inlines?.Text) == raw,
                "clearing native Find changes neither original text nor later exact suffix offsets");
            Console.WriteLine("Native Find CRLF: exact suffix and whole raw phrase, literal and separate blocks stay isolated.");
        }
        finally { window.Close(); }

        static (int Offset, int Length)[] Find(FindTextBlock block, string query)
        {
            block.FindQuery = query;
            return Spans(block);
        }

        static (int Offset, int Length)[] Spans(FindTextBlock block) =>
            ((int Offset, int Length)[])typeof(FindTextBlock)
                .GetMethod("FindSpans", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(block, [])!;
    }
}
