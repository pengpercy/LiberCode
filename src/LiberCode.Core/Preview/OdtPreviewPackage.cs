using System.Buffers.Binary;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace LiberCode.Core.Preview;

internal static class OdtPreviewPackage
{
    internal const int MaximumArchiveBytes = 16 * 1024 * 1024;
    internal const int MaximumContentBytes = 4 * 1024 * 1024;
    internal const int MaximumStyleBytes = 1024 * 1024;
    private const int MaximumEntries = 4096;
    private const int MaximumXmlNodes = 65_536;
    private const int MaximumXmlDepth = 48;

    internal static (XDocument Content, XDocument? Styles, ReadOnlyMemory<byte> ContentBytes) Read(Stream stream, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(stream);
        token.ThrowIfCancellationRequested();
        if (!stream.CanRead || !stream.CanSeek || stream.Length is < 22 or > MaximumArchiveBytes) throw Invalid();
        CheckDirectory(stream);
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > MaximumEntries) throw Invalid();
        ReadOnlyMemory<byte> contentBytes = default;
        var content = XmlFile("content.xml", MaximumContentBytes, required: true)!;
        var styles = XmlFile("styles.xml", MaximumStyleBytes, false);
        return (content, styles, contentBytes);

        XDocument? XmlFile(string name, int limit, bool required)
        {
            var entries = zip.Entries.Where(entry => entry.FullName == name).Take(2).ToArray();
            if (entries.Length == 0 && !required) return null;
            if (entries.Length != 1 || entries[0].Length is <= 0 || entries[0].Length > limit) throw Invalid();
            using var decoded = new MemoryStream((int)entries[0].Length);
            using (var compressed = entries[0].Open())
            {
                var buffer = new byte[8192];
                for (;;)
                {
                    token.ThrowIfCancellationRequested();
                    var count = compressed.Read(buffer);
                    if (count == 0) break;
                    if (decoded.Length + count > limit) throw Invalid();
                    decoded.Write(buffer.AsSpan(0, count));
                }
            }
            if (decoded.Length != entries[0].Length) throw Invalid();
            var bytes = decoded.GetBuffer().AsMemory(0, checked((int)decoded.Length));
            if (name == "content.xml") contentBytes = bytes;
            return ParseBoundedXml(bytes, limit, token);
        }
    }

    internal static XDocument ParseBoundedXml(ReadOnlyMemory<byte> bytes, int limit, CancellationToken token)
    {
        if (bytes.Length <= 0 || bytes.Length > limit ||
            !System.Runtime.InteropServices.MemoryMarshal.TryGetArray(bytes, out var segment) ||
            segment.Array is not { } buffer) throw Invalid();
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = limit,
            MaxCharactersFromEntities = 1024,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        };
        try
        {
            using var decoded = new MemoryStream(buffer, segment.Offset, segment.Count, writable: false);
            // Same depth and node budget for text and optional manifest.
            using (var probe = XmlReader.Create(decoded, settings))
            {
                var count = 0;
                while (probe.Read())
                {
                    token.ThrowIfCancellationRequested();
                    if (probe.Depth >= MaximumXmlDepth || (count += 1 + probe.AttributeCount) > MaximumXmlNodes)
                        throw Invalid();
                }
            }
            decoded.Position = 0;
            using var reader = XmlReader.Create(decoded, settings);
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException) { throw Invalid(); }
    }

    // Safely cap the actual central directory count before ZipArchive materializes all entries.
    private static void CheckDirectory(Stream stream)
    {
        const int eocdLength = 22;
        var archiveLength = stream.Length;
        var tail = new byte[(int)Math.Min(archiveLength, eocdLength + ushort.MaxValue)];
        stream.Position = archiveLength - tail.Length;
        stream.ReadExactly(tail);
        Span<byte> central = stackalloc byte[46];
        for (var index = tail.Length - eocdLength; index >= 0; index--)
        {
            var record = tail.AsSpan(index);
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06054b50 ||
                record.Length != eocdLength + BinaryPrimitives.ReadUInt16LittleEndian(record[20..])) continue;
            var entries = BinaryPrimitives.ReadUInt16LittleEndian(record[10..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
            var bytes = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
            var end = (long)offset + bytes;
            if (BinaryPrimitives.ReadUInt16LittleEndian(record[4..]) != 0 ||
                BinaryPrimitives.ReadUInt16LittleEndian(record[6..]) != 0 ||
                BinaryPrimitives.ReadUInt16LittleEndian(record[8..]) != entries ||
                entries is 0 or > MaximumEntries || bytes < 46L * entries || end != archiveLength - record.Length)
                throw Invalid();
            stream.Position = offset;
            for (var cursor = 0; cursor < entries; cursor++)
            {
                if (end - stream.Position < central.Length) throw Invalid();
                stream.ReadExactly(central);
                if (BinaryPrimitives.ReadUInt32LittleEndian(central) != 0x02014b50 ||
                    BinaryPrimitives.ReadUInt16LittleEndian(central[34..]) != 0)
                    throw Invalid();
                var skip = (long)BinaryPrimitives.ReadUInt16LittleEndian(central[28..]) +
                    BinaryPrimitives.ReadUInt16LittleEndian(central[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(central[32..]);
                if (skip > end - stream.Position) throw Invalid();
                stream.Position += skip;
            }
            if (stream.Position != end) throw Invalid();
            return;
        }
        throw Invalid();
    }

    internal static InvalidDataException Invalid() => new("Invalid or unsupported OpenDocument text preview.");
}
