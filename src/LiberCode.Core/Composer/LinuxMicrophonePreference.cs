using System.Globalization;
using System.Text;

namespace LiberCode.Core.Composer;

public enum LinuxMicrophonePreferenceKind { Absent, SystemDefault, Device, Invalid }

public sealed record LinuxMicrophonePreference(LinuxMicrophonePreferenceKind Kind, LinuxMicrophone? Device = null)
{
    public bool CanUseSystemDefault => Kind is LinuxMicrophonePreferenceKind.Absent or LinuxMicrophonePreferenceKind.SystemDefault;
}

public static class LinuxMicrophonePreferences
{
    internal const string SettingKey = "composer.voice.linuxMicrophone.v1";
    private const string VersionPrefix = "v1:";
    private const string SystemDefault = "default";
    private const string DevicePrefix = "device:";
    private const int MaxLabelLength = 72;
    private const int MaxEncodedLength = 512;
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string EncodeSystemDefault() => EncodeSystemDefault(Guid.NewGuid());

    private static string EncodeSystemDefault(Guid revision) => VersionPrefix + revision.ToString("N") + ":" + SystemDefault;

    public static string? EncodeDevice(LinuxMicrophone device) => EncodeDevice(device, Guid.NewGuid());

    private static string? EncodeDevice(LinuxMicrophone device, Guid revision)
    {
        if (!device.Id.IsValid) return null;
        var label = SanitizeLabel(device.Label);
        if (label.Length == 0) label = device.Id.Card;
        return VersionPrefix + revision.ToString("N") + ":" + DevicePrefix + device.Id.Card + ":" +
            device.Id.Device.ToString(CultureInfo.InvariantCulture) + ":" + Convert.ToBase64String(Utf8.GetBytes(label));
    }

    public static LinuxMicrophonePreference Decode(string? stored)
    {
        if (stored is null) return new(LinuxMicrophonePreferenceKind.Absent);
        if (stored.Length is <= 36 or > MaxEncodedLength || !stored.StartsWith(VersionPrefix, StringComparison.Ordinal) ||
            stored[35] != ':' || !Guid.TryParseExact(stored.AsSpan(3, 32), "N", out var revision) ||
            revision == Guid.Empty || !stored.AsSpan(3, 32).SequenceEqual(revision.ToString("N")))
            return new(LinuxMicrophonePreferenceKind.Invalid);
        var body = stored.AsSpan(36);
        if (body.SequenceEqual(SystemDefault)) return new(LinuxMicrophonePreferenceKind.SystemDefault);
        if (!body.StartsWith(DevicePrefix, StringComparison.Ordinal)) return new(LinuxMicrophonePreferenceKind.Invalid);
        body = body[DevicePrefix.Length..];
        var first = body.IndexOf(':');
        if (first < 1) return new(LinuxMicrophonePreferenceKind.Invalid);
        var afterCard = body[(first + 1)..];
        var second = afterCard.IndexOf(':');
        if (second is < 1 or > 3 ||
            !int.TryParse(afterCard[..second], NumberStyles.None, CultureInfo.InvariantCulture, out var device))
            return new(LinuxMicrophonePreferenceKind.Invalid);
        var id = new LinuxMicrophoneId(body[..first].ToString(), device);
        if (!id.IsValid) return new(LinuxMicrophonePreferenceKind.Invalid);

        try
        {
            var label = Utf8.GetString(Convert.FromBase64String(afterCard[(second + 1)..].ToString()));
            var mic = new LinuxMicrophone(id, label);
            // Round-tripping enforces canonical numeric and Base64 spelling
            // and rejects control-bearing or over-limit stored display names.
            if (!string.Equals(EncodeDevice(mic, revision), stored, StringComparison.Ordinal))
                return new(LinuxMicrophonePreferenceKind.Invalid);
            return new(LinuxMicrophonePreferenceKind.Device, mic);
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException)
        { return new(LinuxMicrophonePreferenceKind.Invalid); }
    }

    // The store always mints the revision; a stale A→B→A sequence
    // cannot revive the first A receipt, even if the caller reuses a request.
    internal static string? RenewForWrite(string requested, string? expected)
    {
        var next = Decode(requested);
        var current = Decode(expected);
        if (next.Kind == current.Kind && next.Device == current.Device) return null;
        return next.Kind switch
        {
            LinuxMicrophonePreferenceKind.SystemDefault => EncodeSystemDefault(),
            LinuxMicrophonePreferenceKind.Device when next.Device is not null => EncodeDevice(next.Device),
            _ => null
        };
    }

    private static string SanitizeLabel(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var result = new StringBuilder(Math.Min(MaxLabelLength, value.Length));
        // Display input may be supplied by a device. Keep the scan bounded
        // even when stripping only controls from malformed input.
        foreach (var rune in value.AsSpan(0, Math.Min(512, value.Length)).EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) continue;
            if (result.Length + rune.Utf16SequenceLength > MaxLabelLength) break;
            result.Append(rune.ToString());
        }
        return result.ToString().Trim();
    }
}
