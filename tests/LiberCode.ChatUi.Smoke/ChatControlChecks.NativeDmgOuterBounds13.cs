using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // This guard receives only the exact embedded frozen fixture, never a
    // filesystem path. All variants are independent in-memory copies.
    internal static void NativeDmgOuterBounds13(byte[] original)
    {
        const string expectedSha = "0095c02d6a08bdf179814bb7d77b7e3fa83283e207655507a42b3450544f7c04";
        const int sector = 512;
        const int hfs = 4;
        const int descriptor = 204;
        const int stride = 40;
        Require(original.Length == 19985 && DmgOuterSha13(original) == expectedSha,
            "frozen exact 19985-byte native DMG input");
        var dataLength = checked((int)DmgOuterU64(original, original.Length - sector + 32));
        var xmlLength = checked((int)DmgOuterU64(original, original.Length - sector + 224));
        Require(dataLength == 11913 && xmlLength == 7560 &&
            DmgOuterU64(original, original.Length - sector + 216) == (ulong)dataLength,
            "frozen exact data/plist captures before trailer");
        var xml = Encoding.UTF8.GetString(original, dataLength, xmlLength);
        var tables = DmgOuterTableLocations13(xml);
        Require(tables.Length == 8, "frozen seven block resources and one auxiliary data field");
        var hfsTable = Convert.FromBase64String(xml.Substring(tables[hfs].Start, tables[hfs].Length));
        Require(hfsTable.Length == 524 && DmgOuterU32(hfsTable, 200) == 8 &&
            DmgOuterU32(hfsTable, descriptor) == 0x80000005 &&
            DmgOuterU64(hfsTable, descriptor + 24) == 0x1902 &&
            DmgOuterU64(hfsTable, descriptor + 32) == 0x1587 &&
            DmgOuterU32(hfsTable, descriptor + 4 * stride) == 2,
            "frozen direct mutation coordinates verified before making any malformed bytes");
        var seen = new HashSet<string>(StringComparer.Ordinal);

        Positive();
        Refuse("trailer signature", Trailer(b => b[0] ^= 1));
        Refuse("trailer version", Trailer(b => DmgOuterWrite32(b, 4, 5)));
        Refuse("trailer size", Trailer(b => DmgOuterWrite32(b, 8, 511)));
        Refuse("trailer multisegment", Trailer(b => DmgOuterWrite32(b, 60, 2)));
        Refuse("nonzero data fork start", Trailer(b => DmgOuterWrite64(b, 24, 1)));
        Refuse("data fork range overflow", Trailer(b => DmgOuterWrite64(b, 32, ulong.MaxValue)));
        Refuse("plist overlaps data fork", Trailer(b => DmgOuterWrite64(b, 216, (ulong)dataLength - 1)));
        Refuse("plist exceeds declared capture", Trailer(b => DmgOuterWrite64(b, 224, (ulong)xmlLength + 1)));
        Refuse("sector budget", Trailer(b => DmgOuterWrite64(b, 492, ulong.MaxValue)));
        Refuse("unsupported checksum type", Trailer(b => DmgOuterWrite32(b, 352, 1)));
        Refuse("master CRC mismatch", Trailer(b => DmgOuterWrite32(b, 360, DmgOuterU32(b, 360) ^ 1)));
        Refuse("truncated trailer", original[..^1]);
        Console.WriteLine("Native DMG outer bounds 13 accepted: twelve exact trailer, fork/plist range, size, segment, checksum and truncation refusals.");

        Refuse("unknown plist key", Rewrite(xml.Replace("<key>blkx</key>", "<key>badx</key>", StringComparison.Ordinal)));
        Refuse("duplicate resource key", Rewrite(xml.Replace("<key>resource-fork</key>", "<key>resource-fork</key><key>resource-fork</key>", StringComparison.Ordinal)));
        Refuse("unknown plist version", Rewrite(xml.Replace("<plist version=\"1.0\">", "<plist version=\"2.0\">", StringComparison.Ordinal)));
        Refuse("invalid block base64", Rewrite(ReplaceData(hfs, "!")));
        // No external target URI is supplied; this is an inert internal entity,
        // which must be refused by the prohibited-DTD path without resolving it.
        const string doctype = "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">";
        Require(xml.Contains(doctype, StringComparison.Ordinal), "exact frozen standard plist declaration");
        Refuse("internal entity declaration", Rewrite(xml.Replace(doctype, "<!DOCTYPE plist [<!ENTITY inert 'test'>]>", StringComparison.Ordinal)));
        Refuse("unexpected XML suffix", Rewrite(xml + "<extra/>"));
        Refuse("duplicate HFS resource ID", Rewrite(xml.Replace("<string>3</string>", "<string>2</string>", StringComparison.Ordinal)));
        Console.WriteLine("Native DMG outer bounds 13 accepted: seven strict plist shape, base64, DTD, duplicate ID and trailing XML refusals.");

        Refuse("mish signature", MutateTable(b => b[0] ^= 1));
        Refuse("mish version", MutateTable(b => DmgOuterWrite32(b, 4, 2)));
        Refuse("partition start overlapping previous", MutateTable(b => DmgOuterWrite64(b, 8, 39)));
        Refuse("partition count beyond declared image", MutateTable(b => DmgOuterWrite64(b, 16, ulong.MaxValue)));
        Refuse("descriptor count beyond limit", MutateTable(b => DmgOuterWrite32(b, 200, 2049)));
        Refuse("unknown compression kind", MutateTable(b => DmgOuterWrite32(b, descriptor, 0x80000006)));
        Refuse("expanded run overlap", MutateTable(b => DmgOuterWrite64(b, descriptor + stride + 8, 0x7d9)));
        Refuse("expanded run gap", MutateTable(b => DmgOuterWrite64(b, descriptor + stride + 8, 0x7db)));
        Refuse("compressed range overlap", MutateTable(b => DmgOuterWrite64(b, descriptor + 24, 0)));
        Refuse("compressed range overflow", MutateTable(b => DmgOuterWrite64(b, descriptor + 32, ulong.MaxValue)));
        Refuse("zero run claims stored data", MutateTable(b => DmgOuterWrite64(b, descriptor + stride + 32, 1)));
        Refuse("ignore run claims stored data", MutateTable(b => DmgOuterWrite64(b, descriptor + 4 * stride + 32, 1)));
        Refuse("missing end marker", MutateTable(b => DmgOuterWrite32(b, descriptor + 7 * stride, 0)));
        Console.WriteLine("Native DMG outer bounds 13 accepted: thirteen strict mish, partition, run coverage, overlap, size, unknown kind, zero/ignore and terminator refusals.");

        var compressedStart = checked((int)DmgOuterU64(hfsTable, descriptor + 24));
        var compressedLength = checked((int)DmgOuterU64(hfsTable, descriptor + 32));
        Require(compressedStart + compressedLength == dataLength, "exact final compressed run reaches captured data end");
        Refuse("invalid zlib header", MutateSource(b => b[compressedStart] ^= 1));
        Refuse("zlib checksum mismatch", MutateSource(b => b[compressedStart + compressedLength - 1] ^= 1));
        Refuse("zlib truncated declared stream", MutateTable(b => DmgOuterWrite64(b, descriptor + 32, (ulong)compressedLength - 1)));
        Refuse("zlib trailing byte", MutateTable(b => DmgOuterWrite64(b, descriptor + 32, (ulong)compressedLength + 1),
            extraDataByte: true));
        // Alter only the declared HFS CRC and recompute the master over all
        // seven table CRC words, so this reaches the actual decoded HFS CRC.
        Refuse("expanded HFS CRC mismatch, valid master", MutateTable(b => DmgOuterWrite32(b, 72, DmgOuterU32(b, 72) ^ 1),
            updateMaster: true));
        Console.WriteLine("Native DMG outer bounds 13 accepted: five bounded zlib framing, Adler, truncation, trailing byte and expanded HFS CRC refusals; valid master for the latter.");

        Positive();
        Require(seen.Count == 37 && DmgOuterSha13(original) == expectedSha,
            "all independent malformed vectors unique, original fixture immutable");
        Console.WriteLine("Native DMG outer bounds 13 accepted: 37 independent malformed in-memory copies fail closed; exact bounded frozen listing remains unchanged before and after, no path IO or mount.");

        void Positive()
        {
            var archive = LocalArchivePreview.Open("frozen-demo.dmg", (byte[])original.Clone());
            var paths = archive.Entries.Select(entry => entry.Path.TrimEnd('/')).Order(StringComparer.Ordinal);
            Require(paths.SequenceEqual(new[] { ".background", ".background/readme.txt", "Demo.app",
                "Demo.app/Contents", "Demo.app/Contents/Info.plist", "Demo.app/Contents/MacOS",
                "Demo.app/Contents/MacOS/Demo" }) &&
                archive.ReadEntry("Applications", out var skipped) == LocalArchiveEntryResult.Unavailable && skipped.IsEmpty,
                "exact seven ordinary frozen entries; no symlink projection or data");
        }

        void Refuse(string label, byte[] bytes)
        {
            var before = DmgOuterSha13(bytes);
            Require(before != expectedSha && seen.Add(before), "independent malformed mutation: " + label);
            var refused = false;
            try { _ = LocalArchivePreview.Open("frozen-demo.dmg", bytes); }
            catch (InvalidDataException) { refused = true; }
            Require(refused && DmgOuterSha13(bytes) == before,
                "malformed in-memory disk image refused without mutation: " + label);
        }

        byte[] Trailer(Action<byte[]> mutate)
        {
            var result = (byte[])original.Clone();
            var trailer = result[^sector..];
            mutate(trailer);
            trailer.CopyTo(result, result.Length - sector);
            return result;
        }

        byte[] MutateSource(Action<byte[]> mutate)
        {
            var result = (byte[])original.Clone();
            mutate(result);
            return result;
        }

        string ReplaceData(int index, string value) =>
            xml[..tables[index].Start] + value + xml[(tables[index].Start + tables[index].Length)..];

        byte[] Rewrite(string value, bool extraDataByte = false, uint? master = null)
        {
            var text = Encoding.UTF8.GetBytes(value);
            var newDataLength = dataLength + (extraDataByte ? 1 : 0);
            var result = new byte[newDataLength + text.Length + sector];
            original.AsSpan(0, dataLength).CopyTo(result);
            if (extraDataByte) result[dataLength] = 0x5a;
            text.CopyTo(result, newDataLength);
            original.AsSpan(original.Length - sector).CopyTo(result.AsSpan(newDataLength + text.Length));
            var trailer = newDataLength + text.Length;
            DmgOuterWrite64(result, trailer + 32, (ulong)newDataLength);
            DmgOuterWrite64(result, trailer + 216, (ulong)newDataLength);
            DmgOuterWrite64(result, trailer + 224, (ulong)text.Length);
            if (master.HasValue) DmgOuterWrite32(result, trailer + 360, master.Value);
            return result;
        }

        byte[] MutateTable(Action<byte[]> mutate, bool extraDataByte = false, bool updateMaster = false)
        {
            var table = (byte[])hfsTable.Clone();
            mutate(table);
            uint? master = null;
            if (updateMaster)
            {
                var crcWords = new byte[7 * 4];
                for (var i = 0; i < 7; i++)
                {
                    var block = i == hfs ? table : Convert.FromBase64String(xml.Substring(tables[i].Start, tables[i].Length));
                    block.AsSpan(72, 4).CopyTo(crcWords.AsSpan(i * 4));
                }
                master = DmgOuterCrc13(crcWords);
            }
            return Rewrite(ReplaceData(hfs, Convert.ToBase64String(table)), extraDataByte, master);
        }
    }

    private static (int Start, int Length)[] DmgOuterTableLocations13(string xml)
    {
        var results = new List<(int, int)>();
        var cursor = 0;
        while (xml.IndexOf("<data>", cursor, StringComparison.Ordinal) is var start && start >= 0)
        {
            start += "<data>".Length;
            var end = xml.IndexOf("</data>", start, StringComparison.Ordinal);
            Require(end >= start, "frozen literal data tag closure");
            results.Add((start, end - start));
            cursor = end + "</data>".Length;
        }
        return results.ToArray();
    }

    private static uint DmgOuterCrc13(ReadOnlySpan<byte> bytes)
    {
        uint crc = uint.MaxValue;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? 0xedb88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }

    private static string DmgOuterSha13(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static uint DmgOuterU32(byte[] bytes, int at) => BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(at, 4));
    private static ulong DmgOuterU64(byte[] bytes, int at) => BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(at, 8));
    private static void DmgOuterWrite32(byte[] bytes, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at, 4), value);
    private static void DmgOuterWrite64(byte[] bytes, int at, ulong value) => BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(at, 8), value);
}
