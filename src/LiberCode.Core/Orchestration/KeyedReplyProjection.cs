using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Projects amendable provider messages into the existing progress and final transcript.</summary>
public sealed class KeyedReplyProjection
{
    private sealed record Entry(int AfterActivityCount, string Timestamp)
    {
        internal string Text { get; set; } = "";
    }

    private const int CharacterLimit = 2_000_000;
    private readonly List<Entry> _ordered = [];
    private readonly Dictionary<string, Entry> _byId = new(StringComparer.Ordinal);
    private Entry? _final;
    private int _characters;

    public bool HasKeyedMessages => _byId.Count > 0;
    public IReadOnlyList<TurnProgressMessage> Progress { get; private set; } = [];
    public string FinalText => _final?.Text ?? "";
    public string FinalTimestamp => _final?.Timestamp ?? "";

    /// <returns>True when a visible change occurred and whether progress rows changed.</returns>
    public bool Apply(string id, string text, bool replace, int afterActivityCount, string timestamp, out bool progressChanged)
    {
        progressChanged = false;
        if (id.Length is < 1 or > 512 || text.Length > CharacterLimit || text.Length == 0 && !replace) return false;
        if (!_byId.TryGetValue(id, out var entry))
        {
            if (_byId.Count >= 1024 || text.Length > CharacterLimit - _characters) return false;
            entry = new(afterActivityCount, timestamp);
            _byId.Add(id, entry);
            _ordered.Add(entry);
        }
        var delta = text.Length - (replace ? entry.Text.Length : 0);
        if (delta > CharacterLimit - _characters || replace && string.Equals(entry.Text, text, StringComparison.Ordinal))
            return false;

        _characters += delta;
        entry.Text = replace ? text : entry.Text + text;
        var final = _ordered.FindLast(item => !string.IsNullOrWhiteSpace(item.Text));
        if (ReferenceEquals(final, _final) && ReferenceEquals(entry, final)) return true;

        _final = final;
        Progress = _ordered.Where(item => !ReferenceEquals(item, final) && !string.IsNullOrWhiteSpace(item.Text))
            .Select(item => new TurnProgressMessage(item.AfterActivityCount, item.Text.Trim(), item.Timestamp)).ToArray();
        progressChanged = true;
        return true;
    }
}
