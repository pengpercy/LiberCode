using System.Buffers.Binary;
using System.IO.Compression;

namespace LiberCode.Core.Preview;

public sealed partial class LocalArchivePreview
{
    private byte[]? _zipSnapshot;
    private Dictionary<string, int>? _zipFiles;
    public bool IsZip => _zipSnapshot is not null;

    private static LocalArchivePreview ReadZip(byte[] snapshot)
    {
        var count = VerifyZipDirectory(snapshot);
        using var stream = new MemoryStream(snapshot, writable: false);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (zip.Entries.Count != count) throw InvalidArchive();
        var entries = new List<LocalArchiveEntry>(count);
        var files = new Dictionary<string, int>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var components = 0;
        for (var i = 0; i < count; i++)
        {
            var entry = zip.Entries[i];
            var path = entry.FullName;
            ValidateName(path);
            var folder = path.EndsWith('/');
            var names = (folder ? path[..^1] : path).Split('/');
            if (names.Length > 48 || (components += names.Length) > 16_384 ||
                names.Any(part => part.Length == 0 || part is "." or ".." ||
                    part.Contains('\\') || part.Contains(':')) || !seen.Add(path)) throw InvalidArchive();
            var mode = (entry.ExternalAttributes >> 16) & 0xf000;
            if (mode != 0 && mode != (folder ? 0x4000 : 0x8000) ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0) throw InvalidArchive();
            if (entry.Length < 0 || entry.Length > uint.MaxValue || folder && entry.Length != 0) throw InvalidArchive();
            entries.Add(new(path, (int)Math.Min(int.MaxValue, entry.Length), folder, entry.LastWriteTime));
            if (!folder) files.Add(path, i);
        }
        return new(entries, new(StringComparer.Ordinal)) { _zipSnapshot = snapshot, _zipFiles = files };
    }

    // Validate actual classic ZIP directory entries before the library
    // materializes them. Do not support encryption, ZIP64, or multi-volume.
    private static int VerifyZipDirectory(ReadOnlySpan<byte> bytes)
    {
        const int footerLength = 22;
        const int headerLength = 46;
        var first = Math.Max(0, bytes.Length - footerLength - ushort.MaxValue);
        for (var i = bytes.Length - footerLength; i >= first; i--)
        {
            var footer = bytes[i..];
            if (U32(footer) != 0x06054b50 || footer.Length != footerLength + U16(footer[20..])) continue;
            var count = U16(footer[10..]);
            var size = U32(footer[12..]);
            var offset = U32(footer[16..]);
            if (count > MaximumEntries || U16(footer[4..]) != 0 || U16(footer[6..]) != 0 ||
                U16(footer[8..]) != count || size < count * headerLength || (long)offset + size != i)
                throw InvalidArchive();
            var position = (int)offset;
            var occupied = new (long Start, long End)[count];
            for (var entry = 0; entry < count; entry++)
            {
                if (i - position < headerLength) throw InvalidArchive();
                var header = bytes[position..i];
                var nameSize = U16(header[28..]);
                var extraSize = U16(header[30..]);
                var commentSize = U16(header[32..]);
                var flags = U16(header[8..]);
                var method = U16(header[10..]);
                var local = U32(header[42..]);
                var compressed = U32(header[20..]);
                var uncompressed = U32(header[24..]);
                var crc = U32(header[16..]);
                if (U32(header) != 0x02014b50 || U16(header[34..]) != 0 ||
                    (flags & 0x2041) != 0 || method is not (0 or 8) ||
                    nameSize is 0 or > 4096 || uncompressed == uint.MaxValue ||
                    (long)local + 30 + compressed > offset ||
                    headerLength + nameSize + extraSize + commentSize > header.Length)
                    throw InvalidArchive();

                var raw = bytes[(int)local..(int)offset];
                var localNameSize = U16(raw[26..]);
                var localExtraSize = U16(raw[28..]);
                var descriptor = (flags & 8) != 0;
                if (U32(raw) != 0x04034b50 || U16(raw[6..]) != flags || U16(raw[8..]) != method ||
                    localNameSize != nameSize || 30L + localNameSize + localExtraSize + compressed > raw.Length ||
                    !raw.Slice(30, localNameSize).SequenceEqual(header.Slice(headerLength, nameSize)) ||
                    !HeaderValueMatches(U32(raw[14..]), crc, descriptor) ||
                    !HeaderValueMatches(U32(raw[18..]), compressed, descriptor) ||
                    !HeaderValueMatches(U32(raw[22..]), uncompressed, descriptor) ||
                    !HasOnlyClassicExtras(raw.Slice(30 + localNameSize, localExtraSize)) ||
                    !HasOnlyClassicExtras(header.Slice(headerLength + nameSize, extraSize)))
                    throw InvalidArchive();
                var localLength = 30 + localNameSize + localExtraSize + (int)compressed;
                if (descriptor)
                {
                    // Classic streaming writers may include the optional signature.
                    // Accept only an exact descriptor agreeing with the central header.
                    var tail = raw[localLength..];
                    var unsigned = MatchesDescriptor(tail, crc, compressed, uncompressed);
                    var signed = tail.Length >= 16 && U32(tail) == 0x08074b50 &&
                        MatchesDescriptor(tail[4..], crc, compressed, uncompressed);
                    if (unsigned == signed) throw InvalidArchive();
                    localLength += signed ? 16 : 12;
                }
                occupied[entry] = (local, (long)local + localLength);
                position += headerLength + nameSize + extraSize + commentSize;
            }
            if (position != i) throw InvalidArchive();
            Array.Sort(occupied, static (left, right) => left.Start.CompareTo(right.Start));
            for (var entry = 1; entry < occupied.Length; entry++)
                if (occupied[entry].Start < occupied[entry - 1].End) throw InvalidArchive();
            return count;
        }
        throw InvalidArchive();

        static bool MatchesDescriptor(ReadOnlySpan<byte> tail, uint crc, uint compressed, uint uncompressed) =>
            tail.Length >= 12 && U32(tail) == crc && U32(tail[4..]) == compressed && U32(tail[8..]) == uncompressed;

        static bool HeaderValueMatches(uint local, uint central, bool descriptor) =>
            local == central || descriptor && local == 0;

        static bool HasOnlyClassicExtras(ReadOnlySpan<byte> extra)
        {
            while (!extra.IsEmpty)
            {
                if (extra.Length < 4 || U16(extra) == 0x0001) return false;
                var length = U16(extra[2..]);
                if (length > extra.Length - 4) return false;
                extra = extra[(length + 4)..];
            }
            return true;
        }

        static ushort U16(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16LittleEndian(data);
        static uint U32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32LittleEndian(data);
    }

    private LocalArchiveEntryResult ReadZipMember(string path, out ReadOnlyMemory<byte> data, CancellationToken token)
    {
        data = default;
        if (_zipSnapshot is not { } snapshot || _zipFiles is not { } files || !files.TryGetValue(path, out var index))
            return LocalArchiveEntryResult.Unavailable;
        try
        {
            using var stream = new MemoryStream(snapshot, writable: false);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var entry = zip.Entries[index];
            if (!string.Equals(entry.FullName, path, StringComparison.Ordinal)) return LocalArchiveEntryResult.Unavailable;
            if (entry.Length > MaximumEntryBytes) return LocalArchiveEntryResult.TooLarge;
            var bytes = new byte[(int)entry.Length];
            using var member = entry.Open();
            var crc = uint.MaxValue;
            for (var offset = 0; offset < bytes.Length;)
            {
                token.ThrowIfCancellationRequested();
                var chunk = bytes.AsSpan(offset, Math.Min(32 * 1024, bytes.Length - offset));
                var count = member.Read(chunk);
                if (count == 0) return LocalArchiveEntryResult.Unavailable;
                foreach (var value in chunk[..count]) crc = ZipCrcTable[(crc ^ value) & 0xff] ^ (crc >> 8);
                offset += count;
            }
            token.ThrowIfCancellationRequested();
            if (member.ReadByte() != -1 || ~crc != entry.Crc32) return LocalArchiveEntryResult.Unavailable;
            data = bytes;
            return LocalArchiveEntryResult.Available;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException)
        {
            return LocalArchiveEntryResult.Unavailable;
        }
    }

    private static readonly uint[] ZipCrcTable = BuildZipCrcTable();

    private static uint[] BuildZipCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var crc = index;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? 0xedb88320u ^ (crc >> 1) : crc >> 1;
            table[index] = crc;
        }
        return table;
    }
}
