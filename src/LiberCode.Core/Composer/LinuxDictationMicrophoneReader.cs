using System.Globalization;
using System.Text;

namespace LiberCode.Core.Composer;

/// <summary>Optional passive Linux PCM inventory. No device handles or subprocess are opened.</summary>
public static class LinuxDictationMicrophoneReader
{
    public static Task<LinuxMicrophoneInventory> ReadAsync(CancellationToken token) =>
        Task.Run(() => Read(token), token);

    private static LinuxMicrophoneInventory Read(CancellationToken token)
    {
        if (!OperatingSystem.IsLinux()) return LinuxMicrophoneInventory.Incomplete;
        try
        {
            const string path = "/proc/asound/pcm";
            var first = ReadText(path, 32 * 1024, token);
            var cards = new Dictionary<int, string>();
            using var source = new StringReader(first);
            var inventory = LinuxDictationMicrophones.Parse(source, index =>
            {
                var id = ReadText(CardIdPath(index), 34, token);
                cards.Add(index, id);
                return id;
            }, listingIsComplete: true);
            if (inventory.Status != LinuxMicrophoneInventoryStatus.Complete ||
                !string.Equals(first, ReadText(path, 32 * 1024, token), StringComparison.Ordinal))
                return LinuxMicrophoneInventory.Incomplete;

            // Refuse to treat a card that was removed/reused between reads as
            // evidence that a saved explicit device is absent.
            foreach (var (index, id) in cards)
                if (!string.Equals(id, ReadText(CardIdPath(index), 34, token), StringComparison.Ordinal))
                    return LinuxMicrophoneInventory.Incomplete;
            token.ThrowIfCancellationRequested();
            return inventory;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return LinuxMicrophoneInventory.Incomplete;
        }
    }

    private static string CardIdPath(int index) =>
        "/proc/asound/card" + index.ToString(CultureInfo.InvariantCulture) + "/id";

    private static string ReadText(string path, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Unexpected passive audio inventory entry.");
        using var reader = new StreamReader(path, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        var data = new StringBuilder();
        Span<char> buffer = stackalloc char[1024];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = reader.Read(buffer[..Math.Min(buffer.Length, limit + 1 - data.Length)]);
            if (count == 0) return data.ToString();
            if (data.Length + count > limit) throw new IOException("Passive audio inventory size exceeded.");
            data.Append(buffer[..count]);
        }
    }
}
