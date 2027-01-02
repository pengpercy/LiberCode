using System.Buffers.Binary;
using System.Text;

namespace LiberCode.Core.Preview;

// Deliberately small HFS+ catalog subset over an already validated, private
// UDIF byte snapshot. No mount, extraction, path resolution, or data fork I/O.
internal static class LocalHfsCatalog
{
    private const uint RootId = 2;
    private const int MaximumEntries = 2048;
    private const int MaximumDepth = 64;
    private const int MaximumPath = 1024;
    private const long HfsEpoch = 2_082_844_800L;
    private static readonly UnicodeEncoding BigEndianUtf16 = new(true, false, true);
    private const string PrivateFiles = "\0\0\0\0HFS+ Private Data";
    private const string PrivateDirectories = ".HFS+ Private Directory Data\r";

    private readonly record struct Fork(int Size, int Start, int Blocks);
    private sealed record Item(uint Id, uint Parent, string Name, bool Directory, bool Skip,
        uint Valence, Fork Data, DateTimeOffset? Modified);
    private sealed record ThreadItem(uint Parent, string Name, bool Directory);

    internal static (List<LocalArchiveEntry> Entries, Dictionary<string, ReadOnlyMemory<byte>> Files)
        Read(UdifHfsSnapshot disk)
    {
        if (disk.Length is < 1536 or > LocalArchivePreview.MaximumArchiveBytes) throw Damaged();
        var header = disk.Read(1024, 512).Span;
        if (!header[..2].SequenceEqual("H+"u8) || U16(header, 2) != 4) throw Damaged();
        // Only an unmounted, non-journaled HFS+ volume. No replay or repair.
        var attributes = U32(header, 4);
        if ((attributes & 0x100) == 0 || (attributes & ~0x80000100u) != 0 || U32(header, 12) != 0)
            throw Damaged();
        var blockSizeValue = U32(header, 40);
        var totalBlocksValue = U32(header, 44);
        // A block must contain its whole reserved primary/alternate header
        // region; smaller allocation blocks would need additional ownership
        // reservations. Keep that separate from this first bounded subset.
        if (blockSizeValue is < 2048 or > 32768 || (blockSizeValue & (blockSizeValue - 1)) != 0 ||
            totalBlocksValue is < 3 or > 131072 || (long)blockSizeValue * totalBlocksValue != disk.Length)
            throw Damaged();
        // Only the exact alternate 512-byte header is needed. Its reserved
        // allocation block may also contain intentionally unreadable free
        // sectors, so never borrow those sectors to validate the header.
        if (!header.SequenceEqual(disk.Read(disk.Length - 1024, 512).Span)) throw Damaged();
        var blockSize = (int)blockSizeValue;
        var totalBlocks = (int)totalBlocksValue;
        if (U32(header, 32) > MaximumEntries || U32(header, 36) > MaximumEntries) throw Damaged();

        var allocation = ParseFork(header, 112, blockSize, totalBlocks);
        var extents = ParseFork(header, 192, blockSize, totalBlocks);
        var catalog = ParseFork(header, 272, blockSize, totalBlocks);
        var extended = ParseFork(header, 352, blockSize, totalBlocks);
        var startup = ParseFork(header, 432, blockSize, totalBlocks);
        if (allocation.Size < (totalBlocks + 7) / 8 || extents.Size == 0 || catalog.Size == 0 ||
            startup.Size != 0) throw Damaged();
        var bitmap = ReadFork(disk, allocation, blockSize);
        var owned = new bool[totalBlocks];
        var allocated = 0;
        for (var i = 0; i < totalBlocks; i++) if (IsAllocated(i)) allocated++;
        if ((long)allocated + U32(header, 48) != totalBlocks) throw Damaged();
        Reserve(0, 1);
        Reserve(totalBlocks - 1, 1);
        ReserveFork(allocation);
        ReserveFork(extents);
        ReserveFork(catalog);
        ReserveFork(extended);
        // This subset admits no overflow lookup or extended attribute data.
        // An empty B-tree is distinct from a corrupt/unreadable tree.
        ReadTree(ReadFork(disk, extents, blockSize), empty: true);
        if (extended.Size != 0) ReadTree(ReadFork(disk, extended, blockSize), empty: true);
        var catalogTree = ReadTree(ReadFork(disk, catalog, blockSize), empty: false);
        var leaf = catalogTree.Span;
        var offsets = NodeOffsets(leaf, U16(leaf, 10));
        var items = new Dictionary<uint, Item>();
        var threads = new Dictionary<uint, ThreadItem>();

        for (var i = 0; i + 1 < offsets.Length; i++)
        {
            var record = leaf[offsets[i]..offsets[i + 1]];
            if (record.Length < 10) throw Damaged();
            var keyLength = U16(record, 0);
            var parent = U32(record, 2);
            var nameLength = U16(record, 6);
            if (nameLength > 255 || keyLength != 6 + 2 * nameLength || 2 + keyLength + 2 > record.Length)
                throw Damaged();
            var name = DecodeName(record.Slice(8, 2 * nameLength));
            var data = record[(2 + keyLength)..];
            var type = U16(data, 0);
            if (type is 3 or 4)
            {
                if (nameLength != 0 || data.Length < 10 || U16(data, 2) != 0) throw Damaged();
                var threadNameLength = U16(data, 8);
                if (threadNameLength > 255 || data.Length != 10 + 2 * threadNameLength ||
                    !threads.TryAdd(parent, new(U32(data, 4), DecodeName(data[10..]), type == 3))) throw Damaged();
                continue;
            }
            if (type is not (1 or 2) || data.Length != (type == 1 ? 88 : 248)) throw Damaged();
            var id = U32(data, 8);
            if (id != RootId && id < 16 || items.Count >= MaximumEntries + 1 || nameLength == 0)
                throw Damaged();
            var mode = U16(data, 42) & 0xf000;
            var isDirectory = type == 1;
            var hidden = isDirectory && parent == RootId && name is PrivateFiles or PrivateDirectories;
            if (!hidden && !SafeName(name)) throw Damaged();
            var symlink = false;
            var valence = isDirectory ? U32(data, 4) : 0;
            var fork = default(Fork);
            if (isDirectory)
            {
                if (mode != 0x4000 || valence > MaximumEntries || hidden && valence != 0) throw Damaged();
            }
            else
            {
                // A known installer shortcut is not an ordinary file. Keep
                // its allocation accounted for, but neither read nor display
                // its target bytes and never follow it. All other special
                // files, hardlinks, compressed forks and resource forks fail.
                symlink = mode == 0xa000 && parent == RootId && name == "Applications" &&
                    data.Slice(48, 4).SequenceEqual("slnk"u8) && data.Slice(52, 4).SequenceEqual("rhap"u8);
                if (!symlink && (mode != 0x8000 || data.Slice(48, 8).IndexOfAnyExcept((byte)0) >= 0) ||
                    (data[41] & 0x20) != 0) throw Damaged();
                fork = ParseFork(data, 88, blockSize, totalBlocks);
                if (ParseFork(data, 168, blockSize, totalBlocks).Size != 0 ||
                    symlink && fork.Size is < 1 or > 1024) throw Damaged();
                ReserveFork(fork);
                // Validate the omitted link's allocated range without ever
                // obtaining or exposing its payload memory.
                if (symlink) disk.ValidateRange(checked(fork.Start * blockSize), checked(fork.Blocks * blockSize));
            }
            var seconds = U32(data, 16);
            DateTimeOffset? modified = seconds == 0 ? null : DateTimeOffset.FromUnixTimeSeconds((long)seconds - HfsEpoch);
            if (!items.TryAdd(id, new(id, parent, name, isDirectory, hidden || symlink, valence, fork, modified)))
                throw Damaged();
        }

        if (!items.TryGetValue(RootId, out var root) || !root.Directory || root.Skip || root.Parent != 1 ||
            items.Values.Count(item => !item.Directory) != U32(header, 32) ||
            items.Values.Count(item => item.Directory) - 1 != U32(header, 36) || threads.Count != items.Count)
            throw Damaged();
        var childCounts = new Dictionary<uint, int>();
        var childNames = new Dictionary<uint, HashSet<string>>();
        foreach (var item in items.Values)
        {
            if (!threads.TryGetValue(item.Id, out var thread) || thread.Parent != item.Parent ||
                thread.Name != item.Name || thread.Directory != item.Directory) throw Damaged();
            if (item.Id == RootId) continue;
            if (!items.TryGetValue(item.Parent, out var parent) || !parent.Directory || parent.Skip)
                throw Damaged();
            childCounts[item.Parent] = childCounts.GetValueOrDefault(item.Parent) + 1;
            if (!childNames.TryGetValue(item.Parent, out var siblings))
                childNames.Add(item.Parent, siblings = new(StringComparer.OrdinalIgnoreCase));
            if (!siblings.Add(item.Name)) throw Damaged();
        }
        if (items.Values.Any(item => item.Directory && item.Valence != childCounts.GetValueOrDefault(item.Id)))
            throw Damaged();
        // No unaccounted allocated blocks, aliases, or hidden backing data.
        // The two volume header blocks, metadata and ordinary/suppressed link
        // forks must be the only claimed allocations in this strict subset.
        for (var i = 0; i < totalBlocks; i++) if (owned[i] != IsAllocated(i)) throw Damaged();

        var entries = new List<LocalArchiveEntry>();
        var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items.Values)
        {
            if (item.Id == RootId || item.Skip) continue;
            var path = PathLabel(item);
            if (!paths.Add(path) || entries.Count >= MaximumEntries) throw Damaged();
            entries.Add(new(path, item.Directory ? 0 : item.Data.Size, item.Directory, item.Modified));
            if (!item.Directory) files.Add(path, ReadFork(disk, item.Data, blockSize));
        }
        if (entries.Count == 0) throw Damaged();
        return (entries, files);

        bool IsAllocated(int block) => (bitmap.Span[block / 8] & (1 << (7 - block % 8))) != 0;
        void ReserveFork(Fork fork)
        {
            if (fork.Blocks != 0) Reserve(fork.Start, fork.Blocks);
        }
        void Reserve(int start, int count)
        {
            if (start < 0 || count <= 0 || count > totalBlocks - start) throw Damaged();
            for (var i = start; i < start + count; i++)
            {
                if (owned[i] || !IsAllocated(i)) throw Damaged();
                owned[i] = true;
            }
        }
        string PathLabel(Item item)
        {
            var parts = new List<string>();
            var seen = new HashSet<uint>();
            var current = item;
            var length = 0;
            while (current.Id != RootId)
            {
                if (current.Skip || parts.Count >= MaximumDepth || !seen.Add(current.Id) ||
                    length + current.Name.Length + (parts.Count == 0 ? 0 : 1) > MaximumPath) throw Damaged();
                length += current.Name.Length + (parts.Count == 0 ? 0 : 1);
                parts.Add(current.Name);
                if (!items.TryGetValue(current.Parent, out var parent) || !parent.Directory) throw Damaged();
                current = parent;
            }
            parts.Reverse();
            return string.Join('/', parts);
        }
    }

    private static Fork ParseFork(ReadOnlySpan<byte> record, int offset, int blockSize, int totalBlocks)
    {
        var data = Slice(record, offset, 80);
        var size = U64(data, 0);
        var blocks = U32(data, 12);
        var first = U32(data, 16);
        var count = U32(data, 20);
        // Only one complete contiguous extent; reject preallocation, overflow,
        // extra extent slots and any arithmetic outside this validated image.
        if (data[24..].IndexOfAnyExcept((byte)0) >= 0 || size > LocalArchivePreview.MaximumArchiveBytes ||
            blocks != count || blocks > totalBlocks || first > totalBlocks || count > totalBlocks - first ||
            count != (size + (ulong)blockSize - 1) / (ulong)blockSize ||
            (count == 0 ? first != 0 : first == 0)) throw Damaged();
        return new((int)size, (int)first, (int)count);
    }

    private static ReadOnlyMemory<byte> ReadFork(UdifHfsSnapshot disk, Fork fork, int blockSize)
    {
        if (fork.Size == 0) return ReadOnlyMemory<byte>.Empty;
        // All physically allocated bytes must originate in an admitted
        // stored/zero range; a fork may not borrow an unreadable ignored run.
        var raw = disk.Read(checked(fork.Start * blockSize), checked(fork.Blocks * blockSize));
        if (raw.Length < fork.Size) throw Damaged();
        return raw[..fork.Size];
    }

    // Only an empty B-tree or a single complete catalog leaf. Validate its
    // header, offsets and map rather than walking arbitrary index/leaf chains.
    private static ReadOnlyMemory<byte> ReadTree(ReadOnlyMemory<byte> tree, bool empty)
    {
        var raw = tree.Span;
        if (raw.Length < 512) throw Damaged();
        var nodeSize = U16(raw, 32);
        if (nodeSize is < 512 or > 32768 || (nodeSize & (nodeSize - 1)) != 0 ||
            raw.Length % nodeSize != 0 || U32(raw, 0) != 0 || U32(raw, 4) != 0 ||
            raw[8] != 1 || raw[9] != 0 || U16(raw, 10) != 3 || U16(raw, 12) != 0) throw Damaged();
        var header = raw[..nodeSize];
        var offsets = NodeOffsets(header, 3);
        if (offsets[0] != 14 || offsets[1] != 120 || offsets[2] != 248) throw Damaged();
        var depth = U16(header, 14);
        var root = U32(header, 16);
        var recordCount = U32(header, 20);
        var firstLeaf = U32(header, 24);
        var lastLeaf = U32(header, 28);
        var totalNodes = U32(header, 36);
        var usedNodes = empty ? 1u : 2u;
        if (totalNodes != raw.Length / nodeSize || totalNodes < usedNodes ||
            U32(header, 40) != totalNodes - usedNodes || (totalNodes + 7) / 8 > offsets[3] - offsets[2])
            throw Damaged();
        var map = header[offsets[2]..offsets[3]];
        if (empty)
        {
            if (depth != 0 || root != 0 || recordCount != 0 || firstLeaf != 0 || lastLeaf != 0) throw Damaged();
            ValidateMap(map, (int)totalNodes, 0);
            return ReadOnlyMemory<byte>.Empty;
        }
        if (U16(header, 34) != 516 || header[51] != 0xcf || U32(header, 52) != 6 ||
            depth != 1 || root != firstLeaf || root != lastLeaf || root == 0 || root >= totalNodes ||
            recordCount is < 1 or > 2 * (MaximumEntries + 1)) throw Damaged();
        ValidateMap(map, (int)totalNodes, (int)root);
        var leaf = tree.Slice(checked((int)root * nodeSize), nodeSize);
        var body = leaf.Span;
        if (U32(body, 0) != 0 || U32(body, 4) != 0 || body[8] != 0xff || body[9] != 1 ||
            U16(body, 10) != recordCount || U16(body, 12) != 0) throw Damaged();
        NodeOffsets(body, (int)recordCount);
        return leaf;
    }

    private static void ValidateMap(ReadOnlySpan<byte> map, int totalNodes, int leaf)
    {
        for (var node = 0; node < totalNodes; node++)
        {
            var used = (map[node / 8] & (1 << (7 - node % 8))) != 0;
            if (used != (node == 0 || node == leaf)) throw Damaged();
        }
    }

    private static int[] NodeOffsets(ReadOnlySpan<byte> node, int records)
    {
        if (records < 1 || records >= (node.Length - 14) / 2) throw Damaged();
        var table = node.Length - 2 * (records + 1);
        var offsets = new int[records + 1];
        var previous = 12;
        for (var i = 0; i <= records; i++)
        {
            var offset = U16(node, node.Length - 2 * (i + 1));
            if ((offset & 1) != 0 || offset < 14 || offset <= previous || offset > table) throw Damaged();
            offsets[i] = offset;
            previous = offset;
        }
        if (offsets[0] != 14 || offsets[^2] >= table) throw Damaged();
        return offsets;
    }

    // First subset is intentionally literal ASCII catalog component labels;
    // no Unicode collation, case-fold aliasing, or OS path interpretation.
    private static bool SafeName(string name) => name.Length is > 0 and <= 255 && name is not ("." or "..") &&
        name[0] != ' ' && name[^1] != ' ' && name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is ' ' or '.' or '-' or '_');

    private static string DecodeName(ReadOnlySpan<byte> bytes)
    {
        try { return BigEndianUtf16.GetString(bytes); }
        catch (DecoderFallbackException) { throw Damaged(); }
    }

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> value, int at, int count)
    {
        if (at < 0 || count < 0 || at > value.Length || count > value.Length - at) throw Damaged();
        return value.Slice(at, count);
    }
    private static ushort U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16BigEndian(Slice(data, at, 2));
    private static uint U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32BigEndian(Slice(data, at, 4));
    private static ulong U64(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt64BigEndian(Slice(data, at, 8));
    private static InvalidDataException Damaged() => new("Unsupported or damaged local HFS+ snapshot.");
}
