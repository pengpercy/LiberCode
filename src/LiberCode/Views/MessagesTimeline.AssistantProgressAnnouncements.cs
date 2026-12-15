using System.ComponentModel;
using System.Globalization;
using System.Text;
using Avalonia.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline
{
    private ChatTurnViewModel? _assistantProgressTurn;
    private SettingsViewModel? _assistantProgressSettings;
    private string? _assistantProgressThread;
    private long _assistantProgressVisit;
    private readonly HashSet<int> _assistantProgressSeen = [];

    private bool OwnsAssistantProgressSurface() =>
        _attachedView && TopLevel.GetTopLevel(this) is MainWindow window &&
        ReferenceEquals(window.FindControl<MessagesTimeline>("Timeline"), this);

    private void ObserveAssistantProgressTail()
    {
        var workspace = _workspace;
        var settings = OwnsAssistantProgressSurface() ? workspace?.Settings : null;
        if (!ReferenceEquals(settings, _assistantProgressSettings))
        {
            if (_assistantProgressSettings is { } previous)
                previous.PropertyChanged -= AssistantProgressSettingsChanged;
            _assistantProgressSettings = settings;
            if (settings is not null) settings.PropertyChanged += AssistantProgressSettingsChanged;
        }
        var thread = workspace?.ActiveThread?.ThreadId;
        var visit = workspace?.ComposerDraftVisit ?? -1;
        var tail = thread is not null && OwnsAssistantProgressSurface() &&
            workspace is { IsImportedPreview: false, IsStaticPreview: false, IsAssistantProgressHostOpen: true } &&
            workspace.ActiveTurns.LastOrDefault() is { IsLive: true, IsReadOnlyConversation: false } active &&
            !active.Record.IsInherited ? active : null;

        if (ReferenceEquals(tail, _assistantProgressTurn) && thread == _assistantProgressThread && visit == _assistantProgressVisit)
            return;
        ResetAssistantProgressAnnouncements();
        _assistantProgressThread = thread;
        _assistantProgressVisit = visit;
        _assistantProgressTurn = tail;
        if (tail is null) return;
        // Attaching/reopening a live conversation adopts existing rows silently.
        // Its still-streaming last block may become an intermediate answer later.
        for (var ordinal = 0; ordinal < tail.StartedAssistantReplyCount; ordinal++)
            if (ordinal != tail.CurrentAssistantReplyOrdinal) _assistantProgressSeen.Add(ordinal);
        tail.LiveAssistantProgressChanged += AssistantProgressChanged;
        tail.PropertyChanged += AssistantProgressTurnChanged;
    }

    private void ResetAssistantProgressAnnouncements()
    {
        if (_assistantProgressTurn is { } previous)
        {
            previous.LiveAssistantProgressChanged -= AssistantProgressChanged;
            previous.PropertyChanged -= AssistantProgressTurnChanged;
        }
        _assistantProgressTurn = null;
        _assistantProgressThread = null;
        _assistantProgressVisit = -1;
        _assistantProgressSeen.Clear();
        AssistantProgressAnnouncementRegion.Clear();
    }

    private void AssistantProgressSettingsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SettingsViewModel.AnnounceAssistantProgress))
            AssistantProgressAnnouncementRegion.Clear();
    }

    private void AssistantProgressTurnChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ChatTurnViewModel.IsLive)) ObserveAssistantProgressTail();
    }

    private void AssistantProgressChanged(ChatTurnViewModel turn, bool announce)
    {
        if (!ReferenceEquals(turn, _assistantProgressTurn) || !turn.IsLive || !OwnsAssistantProgressSurface() ||
            _workspace is not { IsAssistantProgressHostOpen: true } workspace ||
            workspace.ActiveThread?.ThreadId != _assistantProgressThread || workspace.ComposerDraftVisit != _assistantProgressVisit ||
            !ReferenceEquals(workspace.ActiveTurns.LastOrDefault(), turn)) return;
        var ids = turn.LiveAssistantProgressOrdinals;
        var rows = turn.ProgressMessages;
        if (ids.Count != rows.Count) return;
        for (var i = 0; i < rows.Count; i++)
        {
            // Consume skipped/backfilled rows even when this viewport isn't eligible to speak.
            if (!ReferenceEquals(turn, _assistantProgressTurn)) return;
            if (!_assistantProgressSeen.Add(ids[i]) || !announce ||
                !workspace.Settings.AnnounceAssistantProgress || workspace.IsOverlayOpen || !IsEffectivelyVisible ||
                TopLevel.GetTopLevel(this) is not MainWindow { IsActive: true }) continue;
            var snippet = AnnouncementText(rows[i].Markdown);
            if (snippet.Length != 0)
                AssistantProgressAnnouncementRegion.Announce(string.Format(CultureInfo.CurrentCulture,
                    UiText.T("助手：{0}"), snippet));
        }
    }

    private static string AnnouncementText(string markdown)
    {
        const int spokenLimit = 2000, sourceLimit = 4096;
        var source = markdown.Length <= sourceLimit ? markdown : markdown[..sourceLimit];
        // Limit parsing work, and announce authored link labels rather than
        // hidden destinations. Nothing here resolves a link, image or path.
        var plain = new StringBuilder(source.Length);
        for (var i = 0; i < source.Length;)
        {
            if (source[i] == '[' && TranscriptMarkdown.TryReadInlineLink(source, i, out var link))
            {
                plain.Append(link.Label);
                i = link.End;
            }
            else plain.Append(source[i++]);
        }

        var result = new StringBuilder(Math.Min(spokenLimit, plain.Length));
        var space = false;
        var remaining = plain.ToString().AsSpan();
        while (!remaining.IsEmpty)
        {
            var length = StringInfo.GetNextTextElementLength(remaining);
            // Discard the last element if the original source cut might be
            // in the middle of it, including surrogate/ZWJ/combining joins.
            if (source.Length != markdown.Length && length == remaining.Length) break;
            var element = remaining[..length];
            remaining = remaining[length..];
            var whitespace = true;
            var safe = true;
            foreach (var c in element)
            {
                whitespace &= char.IsWhiteSpace(c);
                safe &= !char.IsControl(c);
            }
            if (whitespace)
            {
                space = result.Length != 0;
                continue;
            }
            if (!safe) continue;
            if (result.Length + (space ? 1 : 0) + element.Length > spokenLimit)
                return result.Length == 0 ? "" : result.Append('…').ToString();
            if (space) result.Append(' ');
            space = false;
            result.Append(element);
        }
        if (result.Length != 0 && source.Length != markdown.Length) result.Append('…');
        return result.ToString();
    }
}
