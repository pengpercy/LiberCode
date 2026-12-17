using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline
{
    private int? FindMountedViewportOccurrence(IReadOnlyList<ThreadFindHit> hits, string query)
    {
        if (!OwnsViewport(_follow.Visit) || _scrollAnimating || _workspace is not { } workspace ||
            MessageScroll.GetVisualDescendants().OfType<ScrollContentPresenter>()
                .FirstOrDefault(p => ReferenceEquals(p.FindAncestorOfType<ScrollViewer>(), MessageScroll)) is not { } viewport ||
            !viewport.IsArrangeValid || viewport.Bounds.Height <= 0 || viewport.Bounds.Width <= 0)
            return null;

        var rows = new Dictionary<string, (ChatTurnViewModel Turn, Control Row)>(StringComparer.Ordinal);
        foreach (var row in TurnList.GetRealizedContainers())
        {
            var i = TurnList.IndexFromContainer(row);
            if (i < 0 || i >= workspace.ActiveTurns.Count || !row.IsArrangeValid || !row.IsEffectivelyVisible ||
                row.TranslatePoint(default, viewport) is not { } origin ||
                origin.Y >= viewport.Bounds.Height || origin.Y + row.Bounds.Height <= 0)
                continue;
            var turn = workspace.ActiveTurns[i];
            if (ReferenceEquals(row.DataContext, turn) && !turn.IsLive)
                rows[turn.Record.TurnId] = (turn, row);
        }
        if (rows.Count == 0) return null;

        // Keep the canonical hit and its global index. Local layout offsets
        // only identify where an occurrence is drawn, not its global identity.
        var visible = new Dictionary<(string TurnId, bool User), List<int>>();
        for (var i = 0; i < hits.Count; i++)
        {
            var hit = hits[i];
            if (!rows.ContainsKey(hit.TurnId) || hit.ProgressIndex is not null || hit.AttachmentIndex is not null ||
                hit.PlanActivityIndex is not null || hit.NativeSteerIndex is not null) continue;
            var key = (hit.TurnId, hit.IsUser);
            if (!visible.TryGetValue(key, out var group)) visible[key] = group = [];
            group.Add(i);
        }

        var bestY = double.PositiveInfinity;
        int? best = null;
        foreach (var (key, group) in visible)
        {
            var (turn, row) = rows[key.TurnId];
            IReadOnlyList<FindTextBlock> blocks;
            UserMessageFold? fold = null;
            if (key.User)
            {
                if (turn.HasThreadSender || row.GetVisualDescendants().OfType<Control>()
                    .FirstOrDefault(item => item.Name == "SearchUserMessage" && item.IsEffectivelyVisible)
                    ?.GetVisualDescendants().OfType<UserMessageFold>().FirstOrDefault() is not { Child: FindTextBlock text } userFold ||
                    text.ChatPlainText != turn.UserMessageDisplayText)
                    continue;
                fold = userFold;
                blocks = [text];
            }
            else
            {
                if (row.GetVisualDescendants().OfType<Border>()
                    .FirstOrDefault(item => item.Name == "SearchAssistantMessage" && item.IsEffectivelyVisible)
                    is not { Child: MarkdownBody body } || !ReferenceEquals(body.Turn, turn) ||
                    body.SourceText != turn.AssistantMessage)
                    continue;
                blocks = body.FindRows;
            }

            if (blocks.Count == 0 || blocks.Any(block => !string.Equals(block.FindQuery?.Trim(), query, StringComparison.Ordinal)))
                continue;
            var spans = blocks.Select(block => block.FindSpans()).ToArray();
            if (spans.Sum(items => items.Length) != group.Count) continue;

            var ordinal = 0;
            for (var j = 0; j < blocks.Count; j++)
            {
                var block = blocks[j];
                var matches = spans[j];
                var firstOrdinal = ordinal;
                ordinal += matches.Length;
                if (matches.Length == 0 || !block.IsArrangeValid || !block.IsEffectivelyVisible || !row.IsVisualAncestorOf(block) ||
                    block.TranslatePoint(default, viewport) is not { } start ||
                    start.Y + block.Bounds.Height <= 0 || start.Y >= viewport.Bounds.Height)
                    continue;

                // Text offsets are in layout order; seek past wholly clipped
                // lines without measuring every hit in a long paragraph.
                var lo = 0;
                var hi = matches.Length;
                while (lo < hi)
                {
                    var mid = (lo + hi) / 2;
                    var r = block.BoundsForOffset(matches[mid].Offset);
                    if (start.Y + block.Padding.Top + r.Bottom <= 0) lo = mid + 1;
                    else hi = mid;
                }
                for (var k = lo; k < matches.Length; k++)
                {
                    var index = group[firstOrdinal + k];
                    if (hits[index].Occurrence != firstOrdinal + k) break;
                    var r = block.BoundsForOffset(matches[k].Offset);
                    if (r.Height <= 0 ||
                        (fold is { IsCollapsed: true } && block.Padding.Top + r.Bottom > fold.Bounds.Height))
                        continue;
                    var y = start.Y + block.Padding.Top + r.Y;
                    var x = start.X + block.Padding.Left + r.X;
                    if (y >= viewport.Bounds.Height || y > bestY) break;
                    if (y + r.Height <= 0 || x < 0 || x >= viewport.Bounds.Width) continue;
                    if (y < bestY || best is null || index < best.Value)
                    {
                        bestY = y;
                        best = index;
                    }
                    break;
                }
            }
        }
        return best;
    }
}
