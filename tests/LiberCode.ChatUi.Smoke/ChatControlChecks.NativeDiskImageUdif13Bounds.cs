using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using LiberCode.Core.Preview;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Internal-only controls not duplicated by the public archive refusal suite.
    // The caller supplies the same exact synthetic frozen blob, never a path.
    internal static void NativeDiskImageUdif13Bounds(byte[] original)
    {
        const string expected = "0095c02d6a08bdf179814bb7d77b7e3fa83283e207655507a42b3450544f7c04";
        Require(original.Length == 19985 && Sha(original) == expected, "UDIF direct controls use the exact synthetic frozen bytes");
        var image = LocalUdifHfsImage.Decode(original);
        Require(image.Length == 1912832 && image.Read(1024, 2).Span.SequenceEqual("H+"u8) &&
            image.Read(2010 * 512, 512).Span.IndexOfAnyExcept((byte)0) < 0 &&
            image.Read(3734 * 512, 2).Span.SequenceEqual("H+"u8) &&
            image.Read(3728 * 512, 0).IsEmpty,
            "exact HFS partition, real primary/alternate headers, genuine ZERO data and zero-size range");
        Refuse("ignored first byte", () => image.Read(3728 * 512, 1));
        Refuse("ignored across boundary", () => image.Read(3728 * 512 - 1, 2));
        Refuse("ignored last sector", () => image.Read(3735 * 512, 512));
        Refuse("negative offset", () => image.Read(-1, 1));
        Refuse("negative count", () => image.Read(0, -1));
        Refuse("beyond image", () => image.Read(image.Length, 1));
        Refuse("overflowing range", () => image.Read(int.MaxValue, int.MaxValue));
        Refuse("symlink-style nonpayload ignored allocation validation", () => image.ValidateRange(3728 * 512, 512));
        image.ValidateRange(464 * 4096, 4096); // exact allocated skipped Applications fork, no bytes exposed
        var owned = (byte[])original.Clone();
        var independent = LocalUdifHfsImage.Decode(owned);
        Array.Clear(owned);
        Require(independent.Read(1024, 2).Span.SequenceEqual("H+"u8) && Sha(original) == expected,
            "decoder owns decoded partition, not caller bytes");
        Console.WriteLine("Native UDIF direct 13 accepted: exact frozen primary/alternate headers and ZERO data, eight ignored/range refusals, nonpayload allocation validation and independent snapshot ownership.");

        var dataLength = checked((int)Read64(original.AsSpan(original.Length - 512), 32));
        var plistLength = checked((int)Read64(original.AsSpan(original.Length - 512), 224));
        const string knownDoctype = "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">";
        var frozenXml = Encoding.UTF8.GetString(original, dataLength, plistLength).Replace(knownDoctype, "", StringComparison.Ordinal);
        var originalData = original[..dataLength];
        var originalTrailer = original[^512..];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        TableMutation("excess output despite contiguous descriptors", table =>
        {
            Write64(table, 204 + 16, 2009);
            Write64(table, 204 + 40 + 8, 2009);
            Write64(table, 204 + 40 + 16, 39);
        });
        TableMutation("short output despite contiguous descriptors", table =>
        {
            Write64(table, 204 + 16, 2011);
            Write64(table, 204 + 40 + 8, 2011);
            Write64(table, 204 + 40 + 16, 37);
        });
        // Append a genuine complete second zlib stream from another frozen table;
        // the altered first compressed range stays inside the enlarged data fork.
        var concatenated = originalData.Concat(originalData.AsSpan(5743, 31).ToArray()).ToArray();
        TableMutation("concatenated complete zlib streams", table => Write64(table, 204 + 32, 5511 + 31), concatenated);
        Require(seen.Count == 3 && Sha(original) == expected, "three distinct malformed zlib geometry inputs refused; original immutable");
        Console.WriteLine("Native UDIF direct 13 accepted: three exact excess/short output and concatenated complete-stream refusals with otherwise contiguous descriptors.");

        static void Refuse(string label, Action act)
        {
            var refused = false;
            try { act(); }
            catch (InvalidDataException) { refused = true; }
            Require(refused, "UDIF safety gap accepted: " + label);
        }
        void TableMutation(string label, Action<byte[]> mutate, byte[]? replacementData = null)
        {
            // Known frozen XML only, standard DTD removed, never resolve or access anything.
            var xml = XDocument.Parse(frozenXml);
            var tables = xml.Root!.Element("dict")!.Element("dict")!.Elements("array").First()
                .Elements("dict").Select(dict => dict.Element("data")!).ToArray();
            Require(tables.Length == 7 && dataLength == 11913 && plistLength == 7560, "exact frozen seven resource tables");
            var selected = Convert.FromBase64String(tables[4].Value);
            Require(selected.Length == 524 && Read64(selected, 204 + 8) == 0 && Read64(selected, 204 + 16) == 2010 &&
                Read64(selected, 204 + 24) == 6402 && Read64(selected, 204 + 32) == 5511 &&
                Read64(selected, 244 + 8) == 2010 && Read64(selected, 244 + 16) == 38,
                "exact frozen mutation coordinates before rewriting selected descriptor");
            mutate(selected);
            tables[4].Value = Convert.ToBase64String(selected);
            var bytes = BuildImage(replacementData ?? originalData, xml.ToString(SaveOptions.DisableFormatting));
            var sha = Sha(bytes);
            Require(sha != expected && seen.Add(sha), "independent malformed input: " + label);
            Refuse(label, () => LocalUdifHfsImage.Decode(bytes));
            Require(Sha(bytes) == sha, "malformed compressed input immutable: " + label);
        }
        byte[] BuildImage(byte[] data, string xml)
        {
            var plist = Encoding.UTF8.GetBytes(xml);
            var tail = (byte[])originalTrailer.Clone();
            Write64(tail, 32, (ulong)data.Length);
            Write64(tail, 216, (ulong)data.Length);
            Write64(tail, 224, (ulong)plist.Length);
            return data.Concat(plist).Concat(tail).ToArray();
        }
        static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        static ulong Read64(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt64BigEndian(bytes.Slice(at, 8));
        static void Write64(Span<byte> bytes, int at, ulong value) => BinaryPrimitives.WriteUInt64BigEndian(bytes.Slice(at, 8), value);
    }
}
