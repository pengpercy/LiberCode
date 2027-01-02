using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Core.Preview;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Final-only malformed catalog controls. Each altered first HFS chunk is
    // recompressed, with its exact UDIF range and both CRC levels rebuilt.
    // Decoder acceptance is a prerequisite to each public archive refusal.
    internal static void NativeDmgHfsBounds13(byte[] original)
    {
        const string expectedSha = "0095c02d6a08bdf179814bb7d77b7e3fa83283e207655507a42b3450544f7c04";
        const int sector = 512, dataLength = 11913, compressedStart = 0x1902;
        const int chunkLength = 2010 * sector;
        const int block = 4096, header = 1024, catalog = 242 * block, leaf = catalog + block;
        const int root = 995366, background = 995518, privateDirectory = 995672,
            link = 995792, app = 996064, contents = 996484, contentsThread = 996580,
            info = 996634, mac = 996900, executable = 997032, executableThread = 997288;
        Require(original.Length == 19985 && HfsGuardSha13(original) == expectedSha,
            "nested HFS controls use exact frozen input");
        var decoded = LocalUdifHfsImage.Decode(original);
        var first = decoded.Read(0, chunkLength).ToArray();
        Require(decoded.Length == 467 * block && first.AsSpan(header, 2).SequenceEqual("H+"u8) &&
            HfsGuardU32(first, header + 40) == block && HfsGuardU32(first, header + 44) == 467 &&
            HfsGuardU32(first, header + 272 + 16) == 242 && HfsGuardU16(first, catalog + 32) == block &&
            HfsGuardU16(first, leaf + 10) == 22 && HfsGuardU32(first, root + 8) == 2 &&
            HfsGuardU32(first, background + 8) == 24 && HfsGuardU32(first, privateDirectory + 8) == 17 &&
            HfsGuardU32(first, link + 8) == 23 && HfsGuardU32(first, app + 8) == 18 &&
            HfsGuardU32(first, contents + 8) == 19 && HfsGuardU32(first, info + 8) == 22 &&
            HfsGuardU32(first, mac + 8) == 20 && HfsGuardU32(first, executable + 8) == 21 &&
            HfsGuardU32(first, executableThread + 4) == 20 &&
            HfsGuardU32(first, contentsThread + 4) == 18,
            "exact frozen HFS volume/header/cat leaf and all mutation record identities");
        var exact = (byte[])first.Clone();
        var rom = Encoding.UTF8.GetString(original, dataLength, original.Length - dataLength - sector);
        var slots = new List<(int Start, int Length)>();
        for (var at = 0; rom.IndexOf("<data>", at, StringComparison.Ordinal) is var start && start >= 0;)
        {
            start += 6;
            var end = rom.IndexOf("</data>", start, StringComparison.Ordinal);
            Require(end >= start, "frozen table data closure");
            slots.Add((start, end - start));
            at = end + 7;
        }
        Require(slots.Count == 8, "seven frozen blkx resources and one auxiliary slot");
        var tables = slots.Take(7).Select(slot => Convert.FromBase64String(rom.Substring(slot.Start, slot.Length))).ToArray();
        var hfs = tables[4];
        Require(hfs.Length == 524 && HfsGuardU32(hfs, 200) == 8 &&
            HfsGuardU64(hfs, 204 + 24) == compressedStart && HfsGuardU64(hfs, 204 + 32) == dataLength - compressedStart &&
            HfsGuardU64(hfs, 204 + 16) == 2010,
            "exact frozen last physical zlib run; other stored ranges unchanged");
        var remaining = new List<byte[]>();
        var alternate = decoded.Read(3734 * sector, sector).ToArray();
        Require(alternate.AsSpan().SequenceEqual(first.AsSpan(header, sector)), "exact frozen alternate HFS header matches primary");
        // CRC excludes the exact two ignored runs; all other admitted runs
        // are read from the independently decoded original snapshot.
        for (var i = 1; i < 7; i++)
        {
            var at = 204 + i * 40;
            if (HfsGuardU32(hfs, at) == 2) continue;
            var start = checked((int)HfsGuardU64(hfs, at + 8) * sector);
            var count = checked((int)HfsGuardU64(hfs, at + 16) * sector);
            remaining.Add(decoded.Read(start, count).ToArray());
        }
        Require(HfsGuardCrc13(new[] { first }.Concat(remaining)) == HfsGuardU32(hfs, 72),
            "independent frozen HFS CRC excludes only declared ignore ranges");
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // Repacking unchanged bytes must itself be accepted, proving the
        // mutation writer does not produce a malformed outer envelope.
        var repacked = Repack(first);
        var control = LocalArchivePreview.Open("frozen-demo.dmg", repacked);
        Require(control.Entries.Count == 7 && control.ReadEntry("Demo.app/Contents/MacOS/Demo", out var payload) ==
            LocalArchiveEntryResult.Available && payload.Span.SequenceEqual("#!/bin/sh\necho demo\n"u8) &&
            control.ReadEntry("Applications", out var skippedLink) == LocalArchiveEntryResult.Unavailable && skippedLink.IsEmpty,
            "valid repacked frozen archive exact inert file bytes; never executes excerpt");
        Console.WriteLine("Native DMG HFS bounds 13 preflight: exact frozen HFS geometry, records and CRC; unchanged repacked outer image decodes and lists seven ordinary entries with exact inert Demo bytes and no link data.");

        Bad("volume signature", b => b[header] ^= 1);
        Bad("unsupported HFS+ version", b => HfsGuardW16(b, header + 2, 5));
        Bad("unmirrored alternate header alias", b => b[header + 16] ^= 1, mirrorHeader: false);
        Bad("journal info block present", b => HfsGuardW32(b, header + 12, 1));
        Bad("journaled image", b => HfsGuardW32(b, header + 4, HfsGuardU32(b, header + 4) | 0x2000));
        Bad("not cleanly unmounted", b => HfsGuardW32(b, header + 4, HfsGuardU32(b, header + 4) & ~0x100u));
        Bad("invalid block size", b => HfsGuardW32(b, header + 40, 3072));
        Bad("volume geometry mismatch", b => HfsGuardW32(b, header + 44, 466));
        Bad("allocation count mismatch", b => HfsGuardW32(b, header + 48, 401));
        Bad("too many files", b => HfsGuardW32(b, header + 32, 2049));
        Console.WriteLine("Native DMG HFS bounds 13 accepted: ten volume signature, version, header alias, journaling, geometry, allocation and count refusals after exact outer decode.");

        Bad("catalog extent overlaps allocation bitmap", b => HfsGuardW32(b, header + 272 + 16, 1));
        Bad("catalog extent outside volume", b => HfsGuardW32(b, header + 272 + 16, 467));
        Bad("catalog overflow extent", b => HfsGuardW32(b, header + 272 + 24, 10));
        Bad("catalog oversized logical fork", b => HfsGuardW64(b, header + 272, ulong.MaxValue));
        Bad("file fork overlaps another ordinary file", b => HfsGuardW32(b, executable + 88 + 16, 463));
        Bad("file fork claims unallocated block", b => HfsGuardW32(b, executable + 88 + 16, 100));
        Bad("file overflow fork extent", b => HfsGuardW32(b, executable + 88 + 24, 100));
        Bad("nonempty resource fork", b =>
        {
            HfsGuardW64(b, executable + 168, 1);
            HfsGuardW32(b, executable + 168 + 12, 1);
            HfsGuardW32(b, executable + 168 + 16, 100);
            HfsGuardW32(b, executable + 168 + 20, 1);
        });
        Console.WriteLine("Native DMG HFS bounds 13 accepted: eight catalog/file extent range, overlap, unallocated, overflow, logical size and resource fork refusals after exact outer decode.");

        Bad("nonempty extents overflow tree", b => HfsGuardW16(b, 2 * block + 14, 1));
        Bad("nonempty attributes tree", b => HfsGuardW16(b, 22 * block + 14, 1));
        Bad("catalog multi-depth index tree", b => HfsGuardW16(b, catalog + 14, 2));
        Bad("catalog invalid root node", b => HfsGuardW32(b, catalog + 16, 20));
        Bad("unexpected leaf next pointer", b => HfsGuardW32(b, leaf, 1));
        Bad("leaf record count disagreement", b => HfsGuardW16(b, leaf + 10, 21));
        Bad("leaf overlapping record offsets", b => HfsGuardW16(b, leaf + block - 4, 14));
        Bad("leaf malformed key length", b => HfsGuardW16(b, leaf + 1688, 5));
        Console.WriteLine("Native DMG HFS bounds 13 accepted: eight extents/attributes/catalog tree, root, leaf link/count/offset/key refusals after exact outer decode.");

        Bad("duplicate catalog CNID", b => HfsGuardW32(b, executable + 8, 22));
        Bad("catalog/thread mismatch", b => HfsGuardW32(b, executableThread + 4, 19));
        Bad("file parent is non-directory", b =>
        {
            HfsGuardW32(b, leaf + 1688 + 2, 22);
            HfsGuardW32(b, executableThread + 4, 22);
        });
        Bad("coherent directory parent cycle", b =>
        {
            HfsGuardW32(b, leaf + 1132 + 2, 20);
            HfsGuardW32(b, contentsThread + 4, 20);
            HfsGuardW32(b, app + 4, 0);
            HfsGuardW32(b, mac + 4, 2);
        });
        Bad("unsafe slash name with same thread name", b =>
        {
            HfsGuardW16(b, leaf + 1688 + 8, '/');
            HfsGuardW16(b, executableThread + 10, '/');
        });
        Bad("invalid UTF16 name", b => HfsGuardW16(b, leaf + 1688 + 8, 0xd800));
        Bad("hidden directory claims children", b => HfsGuardW32(b, privateDirectory + 4, 1));
        Bad("ordinary file hardlink Finder type", b => "hlnk"u8.CopyTo(b.AsSpan(executable + 48, 4)));
        Bad("ordinary file compression flag", b => b[executable + 41] |= 0x20);
        Bad("unsupported file mode", b => HfsGuardW16(b, executable + 42, 0x2000));
        Bad("unknown catalog record type", b => HfsGuardW16(b, executable, 5));
        Bad("changed suppressed link Finder type", b => b[link + 48] ^= 1);
        Console.WriteLine("Native DMG HFS bounds 13 accepted: twelve catalog identity/thread/parent/cycle, unsafe name, hidden, hardlink, compression, mode, type and suppressed link refusals after exact outer decode.");

        Require(seen.Count == 38 && HfsGuardSha13(original) == expectedSha && first.SequenceEqual(exact),
            "38 independently malformed reencoded images, frozen captured source immutable");
        Console.WriteLine("Native DMG HFS bounds 13 accepted: 38 nested malformed images each passed exact outer UDIF decode and failed closed at the public archive catalog boundary; no file path, mount, extraction or link read.");

        void Bad(string label, Action<byte[]> mutation, bool mirrorHeader = true)
        {
            var changed = (byte[])first.Clone();
            mutation(changed);
            Require(!changed.SequenceEqual(exact), "nested mutation differs: " + label);
            var bytes = Repack(changed, mirrorHeader);
            var before = HfsGuardSha13(bytes);
            Require(seen.Add(before), "unique nested image: " + label);
            var verified = LocalUdifHfsImage.Decode(bytes);
            Require(verified.Read(0, chunkLength).Span.SequenceEqual(changed) &&
                verified.Read(3734 * sector, sector).Span.SequenceEqual(mirrorHeader ? changed.AsSpan(header, sector) : alternate),
                "nested malformed vector passes exact outer framing and both CRCs: " + label);
            var refused = false;
            try { _ = LocalArchivePreview.Open("frozen-demo.dmg", bytes); }
            catch (InvalidDataException) { refused = true; }
            Require(refused && HfsGuardSha13(bytes) == before, "catalog refused immutable image: " + label);
        }

        byte[] Repack(byte[] changed, bool mirrorHeader = true)
        {
            var compressed = Compress(changed);
            var table = (byte[])hfs.Clone();
            HfsGuardW64(table, 204 + 32, (ulong)compressed.Length);
            var mirror = mirrorHeader && !changed.AsSpan(header, sector).SequenceEqual(alternate);
            var newAlternate = mirror ? changed.AsSpan(header, sector).ToArray() : alternate;
            var alternateCompressed = mirror ? Compress(newAlternate) : Array.Empty<byte>();
            if (mirror)
            {
                // The original alternate stream is left as inert unclaimed
                // bytes; selected new stream follows the altered first run.
                HfsGuardW64(table, 204 + 5 * 40 + 24, (ulong)(compressedStart + compressed.Length));
                HfsGuardW64(table, 204 + 5 * 40 + 32, (ulong)alternateCompressed.Length);
            }
            Require(remaining.Count == 4 && remaining[^1].SequenceEqual(alternate),
                "exact frozen final nonignored run is alternate volume header");
            HfsGuardW32(table, 72, HfsGuardCrc13(new[] { changed }.Concat(remaining.Take(3)).Append(newAlternate)));
            var words = new byte[7 * 4];
            for (var i = 0; i < 7; i++) (i == 4 ? table : tables[i]).AsSpan(72, 4).CopyTo(words.AsSpan(i * 4, 4));
            var slot = slots[4];
            var xml = Encoding.UTF8.GetBytes(rom[..slot.Start] + Convert.ToBase64String(table) + rom[(slot.Start + slot.Length)..]);
            var newDataLength = compressedStart + compressed.Length + alternateCompressed.Length;
            var result = new byte[newDataLength + xml.Length + sector];
            original.AsSpan(0, compressedStart).CopyTo(result);
            compressed.CopyTo(result, compressedStart);
            alternateCompressed.CopyTo(result, compressedStart + compressed.Length);
            xml.CopyTo(result, newDataLength);
            var trailer = newDataLength + xml.Length;
            original.AsSpan(original.Length - sector).CopyTo(result.AsSpan(trailer));
            HfsGuardW64(result, trailer + 32, (ulong)newDataLength);
            HfsGuardW64(result, trailer + 216, (ulong)newDataLength);
            HfsGuardW64(result, trailer + 224, (ulong)xml.Length);
            HfsGuardW32(result, trailer + 360, HfsGuardCrc13(new[] { words }));
            return result;
        }

        static byte[] Compress(byte[] bytes)
        {
            using var output = new MemoryStream();
            using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
                zlib.Write(bytes);
            return output.ToArray();
        }
    }

    private static uint HfsGuardCrc13(IEnumerable<byte[]> runs)
    {
        uint crc = uint.MaxValue;
        foreach (var bytes in runs)
            foreach (var value in bytes)
            {
                crc ^= value;
                for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? 0xedb88320u ^ (crc >> 1) : crc >> 1;
            }
        return ~crc;
    }

    private static string HfsGuardSha13(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static ushort HfsGuardU16(byte[] bytes, int at) => BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(at, 2));
    private static uint HfsGuardU32(byte[] bytes, int at) => BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(at, 4));
    private static ulong HfsGuardU64(byte[] bytes, int at) => BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(at, 8));
    private static void HfsGuardW16(byte[] bytes, int at, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(at, 2), value);
    private static void HfsGuardW32(byte[] bytes, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at, 4), value);
    private static void HfsGuardW64(byte[] bytes, int at, ulong value) => BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(at, 8), value);
}
