using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Projects amendable provider messages into the existing progress and final transcript.</summary>
public sealed class KeyedReplyProjection
{
    private sealed record Entry(int AfterActivityCount, string Timestamp, int Ordinal)
    {
        internal string Text { get; set; } = "";
        internal bool SealAsProgress { get; set; }
    }

    private const int CharacterLimit = 2_000_000;
    private const int EntryLimit = 1024;
    private readonly List<Entry> _ordered = [];
    private readonly Dictionary<string, Entry> _byId = new(StringComparer.Ordinal);
    private Entry? _final;
    private Entry? _openUnkeyed;
    private int _characters;

    public bool HasKeyedMessages => _byId.Count > 0;
    public IReadOnlyList<TurnProgressMessage> Progress { get; private set; } = [];
    public IReadOnlyList<int> ProgressOrdinals { get; private set; } = [];
    public int StartedCount => _ordered.Count;
    public int? FinalOrdinal => _final?.Ordinal;
    public string FinalText => _final?.Text ?? "";
    public string FinalTimestamp => _final?.Timestamp ?? "";

    /// <returns>True when a visible change occurred and whether progress rows changed.</returns>
    public bool Apply(string id, string text, bool replace, int afterActivityCount, string timestamp, out bool progressChanged)
    {
        progressChanged = false;
        if (id.Length is < 1 or > 512 || text.Length > CharacterLimit || text.Length == 0 && !replace) return false;
        if (!_byId.TryGetValue(id, out var entry))
        {
            if (_ordered.Count >= EntryLimit || text.Length > CharacterLimit - _characters) return false;
            entry = new(afterActivityCount, timestamp, _ordered.Count);
            _byId.Add(id, entry);
            _ordered.Add(entry);
        }
        var delta = text.Length - (replace ? entry.Text.Length : 0);
        if (delta > CharacterLimit - _characters || replace && string.Equals(entry.Text, text, StringComparison.Ordinal))
            return false;

        _characters += delta;
        entry.Text = replace ? text : entry.Text + text;
        var changed = Reproject(entry, out progressChanged);
        // A new keyed answer ends the old anonymous stream. An amendment to
        // earlier progress must not split the anonymous answer still streaming.
        if (ReferenceEquals(entry, _final) && _openUnkeyed is { } anonymous && entry.Ordinal > anonymous.Ordinal)
            _openUnkeyed = null;
        return changed;
    }

    /// <summary>Append legacy transport text to the same ordered transcript as keyed messages.</summary>
    public bool AppendUnkeyed(string text, bool startsMessage, int afterActivityCount, string timestamp, out bool progressChanged)
    {
        progressChanged = false;
        if (text.Length == 0 || text.Length > CharacterLimit - _characters) return false;
        var entry = startsMessage ? null : _openUnkeyed;
        if (entry is null)
        {
            if (_ordered.Count >= EntryLimit) return false;
            // Anonymous rows never share a key namespace with provider messages.
            entry = _openUnkeyed = new(afterActivityCount, timestamp, _ordered.Count);
            _ordered.Add(entry);
        }
        _characters += text.Length;
        entry.Text += text;
        return Reproject(entry, out progressChanged);
    }

    /// <summary>Keep a legacy answer inline before the next tool row, without a detached copy.</summary>
    public bool SealUnkeyedMessage()
    {
        if (_openUnkeyed is not { } entry) return false;
        _openUnkeyed = null;
        entry.SealAsProgress = true;
        return Reproject(entry, out _);
    }

    /// <summary>Place the last assistant block before a user steer, preserving its content and key.</summary>
    public bool SealForUserInput()
    {
        if (_final is not { } entry) return false;
        _openUnkeyed = null;
        entry.SealAsProgress = true;
        return Reproject(entry, out _);
    }

    private bool Reproject(Entry changed, out bool progressChanged)
    {
        progressChanged = false;
        var latest = _ordered.FindLast(item => !string.IsNullOrWhiteSpace(item.Text));
        var final = latest is { SealAsProgress: false } ? latest : null;
        var finalChanged = !ReferenceEquals(_final, final) || final is not null && ReferenceEquals(changed, final);
        if (final is not null && ReferenceEquals(_final, final) && ReferenceEquals(changed, final)) return true;

        _final = final;
        var entries = _ordered.Where(item => !ReferenceEquals(item, final) && !string.IsNullOrWhiteSpace(item.Text)).ToArray();
        var progress = entries.Select(item => new TurnProgressMessage(item.AfterActivityCount, item.Text.Trim(), item.Timestamp)).ToArray();
        var ordinals = entries.Select(item => item.Ordinal).ToArray();
        progressChanged = !Progress.SequenceEqual(progress) || !ProgressOrdinals.SequenceEqual(ordinals);
        if (progressChanged)
        {
            Progress = progress;
            ProgressOrdinals = ordinals;
        }
        return finalChanged || progressChanged;
    }
}
