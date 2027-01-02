using System.IO.Compression;
using System.Text;

namespace LiberCode.Core.Preview;

public sealed record LocalArchiveEntry(string Path, int Size, bool Directory, DateTimeOffset? Modified);
public enum LocalArchiveEntryResult { Available, TooLarge, Unavailable }

public sealed partial class LocalArchivePreview
{
    public const int MaximumArchiveBytes = 50 * 1024 * 1024;
    public const int MaximumEntryBytes = 10 * 1024 * 1024;
    private const int MaximumEntries = 2048;
    private const int HeaderSize = 512;
    private readonly Dictionary<string, ReadOnlyMemory<byte>> _files;
    public IReadOnlyList<LocalArchiveEntry> Entries { get; }

    private LocalArchivePreview(List<LocalArchiveEntry> entries, Dictionary<string, ReadOnlyMemory<byte>> files)
    {
        Entries = entries.AsReadOnly();
        _files = files;
    }

    public LocalArchiveEntryResult ReadEntry(string path, out ReadOnlyMemory<byte> data, CancellationToken token = default)
    {
        data = default;
        token.ThrowIfCancellationRequested();
        if (IsZip) return ReadZipMember(path, out data, token);
        if (!_files.TryGetValue(path, out var contents)) return LocalArchiveEntryResult.Unavailable;
        if (contents.Length > MaximumEntryBytes) return LocalArchiveEntryResult.TooLarge;
        data = contents;
        return LocalArchiveEntryResult.Available;
    }

    // The caller transfers the verified, bounded snapshot. Member names are
    // display labels and never become operating-system paths.
    public static LocalArchivePreview Open(string name, byte[] snapshot)
    {
        if (snapshot.Length is 0 or > MaximumArchiveBytes) throw InvalidArchive();
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return ReadZip((byte[])snapshot.Clone()); // validate and retain only our private snapshot
        if (name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase))
        {
            var hfs = LocalHfsCatalog.Read(LocalUdifHfsImage.Decode(snapshot));
            return new(hfs.Entries, hfs.Files);
        }
        var gzip = name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);
        if (!gzip) return ReadTar(snapshot);

        using var compressed = new MemoryStream(snapshot, writable: false);
        using var inflate = new GZipStream(compressed, CompressionMode.Decompress);
        using var expanded = new MemoryStream();
        Span<byte> chunk = stackalloc byte[8192];
        int read;
        while ((read = inflate.Read(chunk)) > 0)
        {
            if (expanded.Length + read > MaximumArchiveBytes) throw InvalidArchive();
            expanded.Write(chunk[..read]);
        }
        var bytes = expanded.GetBuffer().AsMemory(0, (int)expanded.Length);
        if (name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase) ||
            (bytes.Length >= HeaderSize && HasChecksum(bytes.Span[..HeaderSize])))
            return ReadTar(bytes);

        var memberName = name[..^3];
        if (memberName.Length == 0) memberName = "contents";
        ValidateName(memberName);
        return new([new(memberName, bytes.Length, false, null)],
            new(StringComparer.Ordinal) { [memberName] = bytes });
    }

    private static LocalArchivePreview ReadTar(ReadOnlyMemory<byte> bytes)
    {
        var entries = new List<LocalArchiveEntry>();
        var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var offset = 0; offset < bytes.Length;)
        {
            if (bytes.Length - offset < HeaderSize) throw InvalidArchive();
            var header = bytes.Span.Slice(offset, HeaderSize);
            if (header.IndexOfAnyExcept((byte)0) < 0) break;
            if (seen.Count >= MaximumEntries || !HasChecksum(header) ||
                !TryOctal(header.Slice(124, 12), allowEmpty: true, out var size)
                || size > bytes.Length - offset - HeaderSize) throw InvalidArchive();

            var payload = bytes.Slice(offset + HeaderSize, (int)size);
            var next = offset + HeaderSize + ((int)size + HeaderSize - 1) / HeaderSize * HeaderSize;
            if (next > bytes.Length) throw InvalidArchive();
            offset = next;
            var type = header[156];
            if (type is (byte)'L' or (byte)'K' or (byte)'x' or (byte)'g') throw InvalidArchive();
            var name = ReadText(header[..100]);
            if (header.Slice(257, 6).SequenceEqual("ustar\0"u8) && header[263] == (byte)'0' && header[264] == (byte)'0'
                && ReadText(header.Slice(345, 155)) is { Length: > 0 } prefix)
                name = prefix + "/" + name;
            ValidateName(name);
            if (!seen.Add(name)) throw InvalidArchive();

            var directory = type == (byte)'5' || (type != (byte)'1' && name.EndsWith('/'));
            if (type == (byte)'1')
            {
                // Resolve only against earlier in-memory members of this snapshot.
                if (!files.TryGetValue(ReadText(header.Slice(157, 100)), out payload)) continue;
            }
            else if (type is not (0 or (byte)'0' or (byte)'5' or (byte)'7')) continue;
            DateTimeOffset? modified = TryOctal(header.Slice(136, 12), allowEmpty: true, out var seconds)
                && seconds <= 253_402_300_799L ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
            entries.Add(new(name, directory ? 0 : payload.Length, directory, modified));
            if (!directory) files.Add(name, payload);
        }
        return new(entries, files);
    }

    private static bool HasChecksum(ReadOnlySpan<byte> header)
    {
        if (!TryOctal(header.Slice(148, 8), allowEmpty: false, out var stored)) return false;
        var unsigned = 0;
        var signed = 0;
        for (var i = 0; i < HeaderSize; i++)
        {
            var value = i is >= 148 and < 156 ? (byte)32 : header[i];
            unsigned += value;
            signed += unchecked((sbyte)value);
        }
        return stored == unsigned || (stored != 0 && stored == signed);
    }

    private static ReadOnlySpan<byte> BeforeNul(ReadOnlySpan<byte> field) => field.IndexOf((byte)0) is var nul && nul >= 0 ? field[..nul] : field;
    private static string ReadText(ReadOnlySpan<byte> field) => Encoding.UTF8.GetString(BeforeNul(field));
    private static bool TryOctal(ReadOnlySpan<byte> field, bool allowEmpty, out long value)
    {
        field = BeforeNul(field).Trim((byte)32);
        value = 0;
        foreach (var ch in field)
        {
            if (ch is < (byte)'0' or > (byte)'7') return false;
            value = value * 8 + ch - (byte)'0';
        }
        return allowEmpty || !field.IsEmpty;
    }

    private static void ValidateName(string name)
    {
        if (name.Length is 0 or > 1024 || name.Any(char.IsControl)) throw InvalidArchive();
    }

    private static InvalidDataException InvalidArchive() => new("Unsupported or damaged local archive.");
}
