using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace LiberCode.Core.Preview;

/// <summary>Owned, bounded local UDIF partition bytes. Ignored sectors are not data.</summary>
internal sealed class UdifHfsSnapshot
{
    private readonly byte[] _bytes;
    private readonly (int Start, int End)[] _ignored;
    internal UdifHfsSnapshot(byte[] bytes, (int Start, int End)[] ignored)
    {
        _bytes = bytes;
        _ignored = ignored;
    }

    internal int Length => _bytes.Length;

    internal void ValidateRange(int offset, int count)
    {
        if (offset < 0 || count < 0 || offset > _bytes.Length - count ||
            (count != 0 && _ignored.Any(range => offset < range.End && range.Start < offset + count)))
            throw LocalUdifHfsImage.Damaged();
    }

    internal ReadOnlyMemory<byte> Read(int offset, int count)
    {
        ValidateRange(offset, count);
        return _bytes.AsMemory(offset, count);
    }
}

/// <summary>Conservative subset of local, single-segment, ZLIB UDIF containing exactly one HFS partition.
/// No block device, path, filesystem, mount, external process or remote byte source is used.</summary>
internal static class LocalUdifHfsImage
{
    private const int Sector = 512;
    private const int MaximumPlistBytes = 1024 * 1024;
    private const int MaximumPartitions = 32;
    private const int MaximumChunks = 2048;
    private const int MaximumVolumeBytes = 16 * 1024 * 1024;
    private const int MaximumCompressedVolumeBytes = 1024 * 1024;
    private const uint Zero = 0, Ignore = 2, Zlib = 0x80000005, End = 0xffffffff;
    private const string PlistDoctype = "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly uint[] CrcTable = BuildCrcTable();
    private sealed record Chunk(uint Kind, int Start, int Length, int CompressedStart, int CompressedLength);
    private sealed record Partition(bool Hfs, int Start, int Length, uint Crc, IReadOnlyList<Chunk> Chunks);
    private sealed record Resource(string Name, byte[] Data);

    internal static InvalidDataException Damaged() => new("Unsupported or damaged local disk image.");

    internal static UdifHfsSnapshot Decode(byte[] snapshot)
    {
        try { return DecodeCore(snapshot); }
        catch (Exception error) when (error is XmlException or FormatException or DecoderFallbackException or OverflowException or EndOfStreamException)
        { throw Damaged(); }
    }

    private static UdifHfsSnapshot DecodeCore(byte[] bytes)
    {
        if (bytes.Length <= Sector || bytes.Length > LocalArchivePreview.MaximumArchiveBytes) throw Damaged();
        var trailer = bytes.AsSpan(bytes.Length - Sector);
        if (!trailer[..4].SequenceEqual("koly"u8) || U32(trailer, 4) != 4 || U32(trailer, 8) != Sector ||
            U64(trailer, 16) != 0 || U64(trailer, 40) != 0 || U64(trailer, 48) != 0 ||
            (U32(trailer, 56), U32(trailer, 60)) is not ((0u, 0u) or (1u, 1u)) ||
            U32(trailer, 80) != 0 || U32(trailer, 84) != 0 ||
            U32(trailer, 352) != 2 || U32(trailer, 356) != 32 || U32(trailer, 488) != 1)
            throw Damaged();
        var dataStart = Bounded(U64(trailer, 24), bytes.Length - Sector);
        var dataLength = Bounded(U64(trailer, 32), bytes.Length - Sector);
        var plistStart = Bounded(U64(trailer, 216), bytes.Length - Sector);
        var plistLength = Bounded(U64(trailer, 224), MaximumPlistBytes);
        var sectorCount = Bounded(U64(trailer, 492), LocalArchivePreview.MaximumArchiveBytes / Sector);
        // Do not interpret other resource/data forks, gaps or trailing data in this subset.
        if (dataStart != 0 || dataLength == 0 || plistLength == 0 || sectorCount == 0 ||
            dataLength != plistStart || plistLength != bytes.Length - Sector - plistStart) throw Damaged();
        var totalBytes = checked(sectorCount * Sector);
        var resources = ReadPlist(bytes.AsSpan(plistStart, plistLength));
        var partitions = new List<Partition>();
        var storedRanges = new List<(int Start, int End)>();
        int nextPartition = 0, totalChunks = 0;
        uint master = uint.MaxValue;
        Span<byte> crcWord = stackalloc byte[4];
        foreach (var resource in resources)
        {
            var partition = ReadTable(resource, dataLength, totalBytes, ref totalChunks, storedRanges);
            if (partition.Start != nextPartition) throw Damaged();
            nextPartition = checked(partition.Start + partition.Length);
            BinaryPrimitives.WriteUInt32BigEndian(crcWord, partition.Crc);
            UpdateCrc(ref master, crcWord);
            partitions.Add(partition);
        }
        if (nextPartition != totalBytes || ~master != U32(trailer, 360)) throw Damaged();
        var ranges = storedRanges.OrderBy(range => range.Start).ToArray();
        for (var i = 1; i < ranges.Length; i++) if (ranges[i - 1].End > ranges[i].Start) throw Damaged();
        var hfs = partitions.Where(partition => partition.Hfs).ToArray();
        if (hfs.Length != 1 || hfs[0].Length is < 1536 or > MaximumVolumeBytes ||
            hfs[0].Chunks.Sum(chunk => (long)chunk.CompressedLength) > MaximumCompressedVolumeBytes)
            throw Damaged();

        // Allocate once only after all descriptor ranges and global budgets are known.
        var volume = new byte[hfs[0].Length];
        var ignored = new List<(int Start, int End)>();
        uint crc = uint.MaxValue;
        foreach (var chunk in hfs[0].Chunks)
        {
            var output = volume.AsSpan(chunk.Start, chunk.Length);
            if (chunk.Kind == Ignore)
            {
                ignored.Add((chunk.Start, chunk.Start + chunk.Length));
                continue; // UDIF CRC excludes ignored sectors; those bytes must remain unreadable.
            }
            if (chunk.Kind == Zlib) InflateExact(bytes, chunk, output);
            UpdateCrc(ref crc, output);
        }
        if (~crc != hfs[0].Crc) throw Damaged();
        return new(volume, ignored.ToArray());
    }

    private static Partition ReadTable(Resource resource, int dataLength, int totalBytes,
        ref int totalChunks, List<(int Start, int End)> storedRanges)
    {
        var table = resource.Data.AsSpan();
        if (table.Length < 244 || !table[..4].SequenceEqual("mish"u8) || U32(table, 4) != 1 ||
            U64(table, 24) != 0 || U32(table, 64) != 2 || U32(table, 68) != 32) throw Damaged();
        var start = checked(Bounded(U64(table, 8), totalBytes / Sector) * Sector);
        var length = checked(Bounded(U64(table, 16), totalBytes / Sector) * Sector);
        if (length == 0 || start > totalBytes - length) throw Damaged();
        var count = Bounded(U32(table, 200), MaximumChunks);
        if (count < 2 || totalChunks > MaximumChunks - count || table.Length != 204 + count * 40) throw Damaged();
        totalChunks += count;
        bool hfs = resource.Name.EndsWith(")", StringComparison.Ordinal) && PartitionType(resource.Name) == "Apple_HFS";
        if (!hfs && PartitionType(resource.Name) is not ("MBR" or "Primary GPT Header" or "Primary GPT Table" or
            "Apple_Free" or "Backup GPT Table" or "Backup GPT Header")) throw Damaged();
        var chunks = new List<Chunk>();
        var next = 0;
        for (var index = 0; index < count; index++)
        {
            var descriptor = table.Slice(204 + index * 40, 40);
            var kind = U32(descriptor, 0);
            var relative = checked(Bounded(U64(descriptor, 8), length / Sector) * Sector);
            var expanded = checked(Bounded(U64(descriptor, 16), length / Sector) * Sector);
            var compressedStart = Bounded(U64(descriptor, 24), dataLength);
            var compressedLength = Bounded(U64(descriptor, 32), dataLength);
            if (relative != next || relative > length - expanded || compressedStart > dataLength - compressedLength)
                throw Damaged();
            if (kind == End)
            {
                if (index != count - 1 || relative != length || expanded != 0 || compressedStart != 0 || compressedLength != 0)
                    throw Damaged();
                break;
            }
            if (index == count - 1 || expanded == 0) throw Damaged();
            if (kind == Zlib)
            {
                if (compressedLength < 6) throw Damaged();
                storedRanges.Add((compressedStart, compressedStart + compressedLength));
            }
            else if (kind is not (Zero or Ignore) || compressedLength != 0) throw Damaged();
            chunks.Add(new(kind, relative, expanded, compressedStart, compressedLength));
            next += expanded;
        }
        return new(hfs, start, length, U32(table, 72), chunks);
    }

    private static string PartitionType(string name)
    {
        var open = name.LastIndexOf('(');
        var colon = name.LastIndexOf(':');
        if (open < 0 || colon <= open || !name.EndsWith(')')) throw Damaged();
        var ordinal = name.AsSpan(colon + 1, name.Length - colon - 2).Trim();
        if (ordinal.IsEmpty || ordinal.Length > 3 || !AllAsciiDigits(ordinal)) throw Damaged();
        return name[(open + 1)..colon].Trim();
    }

    private static bool AllAsciiDigits(ReadOnlySpan<char> value)
    {
        foreach (var ch in value) if (!char.IsAsciiDigit(ch)) return false;
        return true;
    }

    private static IReadOnlyList<Resource> ReadPlist(ReadOnlySpan<byte> source)
    {
        var text = StrictUtf8.GetString(source);
        // The standard Apple plist declaration is inert format syntax. Strip only the
        // literal declaration, never resolve the DTD, and prohibit every other DTD/entity.
        var declaration = text.IndexOf(PlistDoctype, StringComparison.Ordinal);
        if (declaration >= 0)
        {
            var prefix = text.AsSpan(0, declaration).Trim();
            if (!prefix.IsEmpty && !prefix.SequenceEqual("<?xml version=\"1.0\" encoding=\"UTF-8\"?>")) throw Damaged();
            text = text.Remove(declaration, PlistDoctype.Length);
        }
        using var input = new StringReader(text);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumPlistBytes,
            MaxCharactersFromEntities = 1024,
            IgnoreWhitespace = true
        });
        reader.MoveToContent();
        if (reader.Name != "plist" || reader.NamespaceURI.Length != 0 || reader.AttributeCount != 1 ||
            reader.GetAttribute("version") != "1.0" || reader.IsEmptyElement) throw Damaged();
        reader.ReadStartElement("plist");
        Start(reader, "dict");
        Key(reader, "resource-fork");
        Start(reader, "dict");
        // Accept exactly the bounded resource dictionary emitted by this format;
        // its auxiliary plist data is only validated as inert base64, never interpreted.
        Key(reader, "blkx");
        var resources = ReadResources(reader, MaximumPartitions, blockTable: true);
        if (resources.Count == 0) throw Damaged();
        Key(reader, "plst");
        _ = ReadResources(reader, 1, blockTable: false);
        Finish(reader, "dict");
        Finish(reader, "dict");
        Finish(reader, "plist");
        if (!reader.EOF) throw Damaged();
        return resources;
    }

    private static List<Resource> ReadResources(XmlReader reader, int maximum, bool blockTable)
    {
        Start(reader, "array");
        var resources = new List<Resource>();
        while (IsElement(reader, "dict"))
        {
            if (resources.Count >= maximum) throw Damaged();
            Start(reader, "dict");
            Key(reader, "Attributes");
            if (Value(reader, "string", 16) != "0x0050") throw Damaged();
            string? cfName = null;
            if (blockTable)
            {
                Key(reader, "CFName");
                cfName = Value(reader, "string", 256);
            }
            Key(reader, "Data");
            var data = Convert.FromBase64String(Value(reader, "data", 128 * 1024));
            if (data.Length == 0 || data.Length > (blockTable ? 204 + MaximumChunks * 40 : 4096)) throw Damaged();
            Key(reader, "ID");
            var id = Value(reader, "string", 8);
            if (id != (blockTable ? resources.Count - 1 : resources.Count).ToString(System.Globalization.CultureInfo.InvariantCulture)) throw Damaged();
            Key(reader, "Name");
            var name = Value(reader, "string", 256);
            if (blockTable && (name != cfName || name.Length == 0) || !blockTable && name.Length != 0) throw Damaged();
            Finish(reader, "dict");
            resources.Add(new(name, data));
        }
        Finish(reader, "array");
        return resources;
    }

    private static bool IsElement(XmlReader reader, string name) => reader.NodeType == XmlNodeType.Element &&
        reader.Name == name && reader.NamespaceURI.Length == 0 && reader.AttributeCount == 0;
    private static void Start(XmlReader reader, string name)
    {
        if (!IsElement(reader, name) || reader.IsEmptyElement) throw Damaged();
        reader.ReadStartElement(name);
    }
    private static void Finish(XmlReader reader, string name)
    {
        if (reader.NodeType != XmlNodeType.EndElement || reader.Name != name || reader.NamespaceURI.Length != 0) throw Damaged();
        reader.ReadEndElement();
    }
    private static void Key(XmlReader reader, string key)
    {
        if (Value(reader, "key", 64) != key) throw Damaged();
    }
    private static string Value(XmlReader reader, string name, int maximum)
    {
        if (!IsElement(reader, name)) throw Damaged();
        var text = reader.ReadElementContentAsString();
        if (text.Length > maximum) throw Damaged();
        return text;
    }

    private static void InflateExact(byte[] source, Chunk chunk, Span<byte> output)
    {
        var compressed = source.AsSpan(chunk.CompressedStart, chunk.CompressedLength);
        // No preset dictionary, non-DEFLATE method, invalid zlib header or trailing bytes.
        if ((compressed[0] & 15) != 8 || (compressed[0] >> 4) > 7 ||
            ((compressed[0] << 8) | compressed[1]) % 31 != 0 || (compressed[1] & 32) != 0) throw Damaged();
        using var input = new ExactCompressedStream(source, chunk.CompressedStart, chunk.CompressedLength);
        using var inflate = new ZLibStream(input, CompressionMode.Decompress, leaveOpen: true);
        for (var written = 0; written < output.Length;)
        {
            var count = inflate.Read(output.Slice(written, Math.Min(32768, output.Length - written)));
            if (count <= 0) throw Damaged();
            written += count;
        }
        if (inflate.ReadByte() != -1 || input.Position != input.Length) throw Damaged();
        uint a = 1, b = 0;
        foreach (var value in output)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }
        if ((b << 16 | a) != U32(compressed, compressed.Length - 4)) throw Damaged();
    }

    // Bounded compressed input budget above makes one-byte delivery affordable.
    // Prevent ZLibStream read-ahead from hiding bytes after the actual zlib stream.
    private sealed class ExactCompressedStream(byte[] source, int start, int length) : Stream
    {
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            // A complete zlib stream terminates from its own checksum/end marker.
            // If the inflater asks for more, reject instead of silently supplying EOF.
            if (_position == length) throw new EndOfStreamException();
            buffer[0] = source[start + _position++];
            return 1;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static int Bounded(ulong value, int maximum) => maximum >= 0 && value <= (ulong)maximum ? (int)value : throw Damaged();
    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(offset, 4));
    private static ulong U64(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt64BigEndian(bytes.Slice(offset, 8));
    private static void UpdateCrc(ref uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes) crc = CrcTable[(crc ^ value) & 255] ^ (crc >> 8);
    }
    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var crc = index;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? 0xedb88320u ^ (crc >> 1) : crc >> 1;
            table[index] = crc;
        }
        return table;
    }
}
