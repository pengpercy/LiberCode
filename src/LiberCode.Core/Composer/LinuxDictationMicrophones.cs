using System.Globalization;
using System.Text;

namespace LiberCode.Core.Composer;

public enum LinuxMicrophoneInventoryStatus { Checking, Incomplete, Complete }

public readonly record struct LinuxMicrophoneId(string Card, int Device)
{
    public bool IsValid => Device is >= 0 and <= 255 && IsCardId(Card);

    internal static bool IsCardId(string? value)
    {
        if (value is not { Length: > 0 and <= 32 } || !char.IsAsciiLetter(value[0])) return false;
        foreach (var ch in value)
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '_') return false;
        return true;
    }
}

public sealed record LinuxMicrophone(LinuxMicrophoneId Id, string Label);

public sealed record LinuxMicrophoneInventory(LinuxMicrophoneInventoryStatus Status, IReadOnlyList<LinuxMicrophone> Devices)
{
    public static LinuxMicrophoneInventory Checking { get; } = new(LinuxMicrophoneInventoryStatus.Checking, []);
    public static LinuxMicrophoneInventory Incomplete { get; } = new(LinuxMicrophoneInventoryStatus.Incomplete, []);
}

public sealed record LinuxMicrophoneOption(LinuxMicrophoneId? Id, string Label);
public sealed record LinuxMicrophonePicker(bool IsEnabled, LinuxMicrophoneOption Selected,
    IReadOnlyList<LinuxMicrophoneOption> Options, bool IsPreferredTargetAvailable);

/// <summary>Pure ALSA metadata reader. The caller supplies one bounded, owned kernel snapshot;
/// this type does not access a filesystem, a device, or a recording process.</summary>
public static class LinuxDictationMicrophones
{
    private const int SnapshotLimit = 32 * 1024;
    private const int LineLimit = 768;
    private const int EndpointLimit = 128;
    private const int LabelLimit = 72;

    public static LinuxMicrophoneInventory Parse(TextReader pcm, Func<int, string?> cardId, bool listingIsComplete)
    {
        if (!listingIsComplete) return LinuxMicrophoneInventory.Incomplete;
        try { return ReadCompleteSnapshot(pcm, cardId); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { return LinuxMicrophoneInventory.Incomplete; }
    }

    private static LinuxMicrophoneInventory ReadCompleteSnapshot(TextReader pcm, Func<int, string?> cardId)
    {
        var text = new StringBuilder();
        Span<char> buffer = stackalloc char[1024];
        while (true)
        {
            var count = pcm.Read(buffer[..Math.Min(buffer.Length, SnapshotLimit + 1 - text.Length)]);
            if (count == 0) break;
            if (text.Length + count > SnapshotLimit) return LinuxMicrophoneInventory.Incomplete;
            text.Append(buffer[..count]);
        }

        // Kernel PCM rows are newline-terminated. A successful read of a
        // clipped last row is not evidence that a saved device is absent.
        if (text.Length > 0 && text[^1] != '\n') return LinuxMicrophoneInventory.Incomplete;
        var endpoints = new HashSet<(int Card, int Device)>();
        var resolvedCards = new Dictionary<int, string>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        var devices = new List<LinuxMicrophone>();
        using var lines = new StringReader(text.ToString());
        while (lines.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            if (line.Length > LineLimit || endpoints.Count >= EndpointLimit ||
                !TryReadEndpoint(line, out var card, out var device, out var description, out var isCapture) ||
                !endpoints.Add((card, device))) return LinuxMicrophoneInventory.Incomplete;
            if (!resolvedCards.TryGetValue(card, out var stable))
            {
                var id = cardId(card);
                // Kernel card-id files are one identifier plus an optional line ending.
                // A failed/anonymous lookup makes this snapshot unsuitable for fallback.
                if (id is not { Length: > 0 and <= 34 }) return LinuxMicrophoneInventory.Incomplete;
                stable = id.EndsWith("\r\n", StringComparison.Ordinal) ? id[..^2] :
                    id.EndsWith('\n') ? id[..^1] : id;
                if (!LinuxMicrophoneId.IsCardId(stable) || !usedNames.Add(stable))
                    return LinuxMicrophoneInventory.Incomplete;
                resolvedCards.Add(card, stable);
            }
            if (isCapture)
            {
                var id = new LinuxMicrophoneId(stable, device);
                var name = Label(description);
                devices.Add(new(id, name.Length > 0 ? name : stable));
            }
        }
        return new(LinuxMicrophoneInventoryStatus.Complete, devices
            .OrderBy(device => device.Id.Card, StringComparer.Ordinal).ThenBy(device => device.Id.Device).ToArray());
    }

    public static LinuxMicrophonePicker Project(LinuxMicrophoneInventory inventory, LinuxMicrophone? saved,
        string defaultLabel)
    {
        var automatic = new LinuxMicrophoneOption(null, defaultLabel);
        List<LinuxMicrophoneOption> options = [automatic];
        var ready = inventory.Status == LinuxMicrophoneInventoryStatus.Complete;
        if (ready)
            foreach (var device in inventory.Devices)
                options.Add(new(device.Id, device.Label));
        if (saved is null || !saved.Id.IsValid)
            return new(inventory.Status != LinuxMicrophoneInventoryStatus.Checking, automatic, options, saved is null);
        if (ready)
        {
            var live = options.FirstOrDefault(row => row.Id == saved.Id);
            // The UI may display default on confirmed absence. Do not silently
            // redirect recording away from an explicitly saved device.
            return new(true, live ?? automatic, options, live is not null);
        }

        var label = Label(saved.Label);
        var preserved = new LinuxMicrophoneOption(saved.Id, label.Length > 0 ? label : saved.Id.Card);
        options.Add(preserved);
        return new(inventory.Status != LinuxMicrophoneInventoryStatus.Checking, preserved, options, false);
    }

    private static bool TryReadEndpoint(string line, out int card, out int device, out string description, out bool canCapture)
    {
        card = 0;
        device = 0;
        description = "";
        canCapture = false;
        var colon = line.IndexOf(':');
        if (colon < 3 || colon > 7) return false;
        var prefix = line.AsSpan(0, colon);
        var dash = prefix.IndexOf('-');
        if (dash < 1 || !ReadNumber(prefix[..dash], 255, out card) ||
            !ReadNumber(prefix[(dash + 1)..], 255, out device)) return false;
        var fields = line[(colon + 1)..].Split(" : ", StringSplitOptions.None);
        if (fields.Length < 3) return false;

        // ALSA appends at least one typed count after the two descriptive fields.
        // Do not infer capture from the human-readable description.
        var seenPlayback = false;
        var seenCapture = false;
        foreach (var raw in fields.Skip(2))
        {
            var field = raw.AsSpan().Trim();
            var i = field.IndexOf(' ');
            if (i is < 1 or > 8 || !ReadNumber(field[(i + 1)..], 255, out var count) || count == 0) return false;
            if (field[..i].SequenceEqual("capture") && !seenCapture)
                seenCapture = true;
            else if (field[..i].SequenceEqual("playback") && !seenPlayback)
                seenPlayback = true;
            else return false;
        }
        canCapture = seenCapture;
        description = fields[0];
        return seenPlayback || seenCapture;
    }

    private static bool ReadNumber(ReadOnlySpan<char> text, int ceiling, out int result)
    {
        result = 0;
        if (text.Length is 0 or > 3) return false;
        foreach (var ch in text) if (!char.IsAsciiDigit(ch)) return false;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result <= ceiling;
    }

    private static string Label(string value)
    {
        var builder = new StringBuilder(Math.Min(LabelLimit, value.Length));
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) continue;
            if (builder.Length + rune.Utf16SequenceLength > LabelLimit) break;
            builder.Append(rune.ToString());
        }
        return builder.ToString().Trim();
    }
}
