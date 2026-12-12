using System.IO.Compression;
using System.Text;

namespace LiberCode.TestFixtures;

internal static class LocalTarFixture
{
    internal const int Oversized = 10 * 1024 * 1024 + 1;

    internal static byte[] Mixed()
    {
        var large = new byte[Oversized];
        Array.Fill(large, (byte)'a');
        return Tar(false, ("before.txt", "before"u8.ToArray(), null), ("large.txt", large, null),
            ("empty.txt", [], null), ("large-link.txt", [], "large.txt"), ("after.txt", "after"u8.ToArray(), null));
    }

    internal static byte[] NormalizedPaths() => Tar(false,
        ("/a//hello.txt", "nested hello"u8.ToArray(), null),
        ("a/hello.txt", "plain hello"u8.ToArray(), null),
        ("./a/./dot.txt", "dot hello"u8.ToArray(), null), (".", [], null));

    internal static byte[] GzipTar() => Gzip(Tar(true, ("notes.txt", "hi\n"u8.ToArray(), null)));

    internal static byte[] GzipNonTar()
    {
        var bytes = Enumerable.Repeat((byte)'a', 2048).ToArray();
        WriteMagic(bytes);
        return Gzip(bytes);
    }

    private static byte[] Tar(bool magic, params (string Name, byte[] Payload, string? Link)[] members)
    {
        var bytes = new byte[1024 + members.Sum(item => 512 + (item.Payload.Length + 511) / 512 * 512)];
        var offset = 0;
        foreach (var (name, payload, link) in members)
        {
            var header = bytes.AsSpan(offset, 512);
            Encoding.ASCII.GetBytes(name, header);
            Encoding.ASCII.GetBytes(Convert.ToString(payload.Length, 8)!.PadLeft(11, '0') + "\0", header[124..]);
            "00000000000\0"u8.CopyTo(header[136..]);
            header.Slice(148, 8).Fill(32);
            header[156] = name == "." ? (byte)'5' : link is null ? (byte)'0' : (byte)'1';
            if (link is not null) Encoding.ASCII.GetBytes(link, header[157..]);
            if (magic) WriteMagic(header);
            var sum = 0;
            foreach (var value in header) sum += value;
            Encoding.ASCII.GetBytes(Convert.ToString(sum, 8)!.PadLeft(6, '0') + "\0 ", header[148..]);
            payload.AsSpan().CopyTo(bytes.AsSpan(offset + 512));
            offset += 512 + (payload.Length + 511) / 512 * 512;
        }
        return bytes;
    }

    private static void WriteMagic(Span<byte> bytes)
    {
        "ustar\0"u8.CopyTo(bytes[257..]);
        "00"u8.CopyTo(bytes[263..]);
    }

    private static byte[] Gzip(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var zip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(bytes);
        return output.ToArray();
    }
}
