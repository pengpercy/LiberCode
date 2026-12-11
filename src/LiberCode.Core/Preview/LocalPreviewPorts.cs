using System.Globalization;
using System.Net;
using System.Net.Sockets;
using LiberCode.Core.Projects;

namespace LiberCode.Core.Preview;

public sealed record PreviewTerminalOwner(int Pid, ulong StartTicks);

public sealed class LocalPreviewPort
{
    internal LocalPreviewPort(PreviewTerminalOwner root, PreviewTerminalOwner process, string checkout,
        IPAddress address, int port, ulong inode)
        => (Root, Process, Checkout, Address, Port, Inode) = (root, process, checkout, address, port, inode);

    internal PreviewTerminalOwner Root { get; }
    internal PreviewTerminalOwner Process { get; }
    internal string Checkout { get; }
    internal IPAddress Address { get; }
    internal ulong Inode { get; }
    public int Port { get; }
    public string Url => new UriBuilder("http", Address.ToString(), Port).Uri.AbsoluteUri;

    public bool Matches(Uri uri) => LocalPreviewPorts.IsExactlyLoopback(Address) &&
        uri.Scheme is ("http" or "https") && uri.UserInfo.Length == 0 && uri.Port == Port &&
        (uri.IdnHost.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(uri.DnsSafeHost, out var address) && Address.Equals(address));
}

/// <summary>Read-only Linux proc metadata for explicitly owned terminal descendants; never probes a network port.</summary>
public static class LocalPreviewPorts
{
    private const int MaxProcesses = 64;
    private const int MaxDescriptors = 4096;
    private const int MaxListeners = 4096;

    public static bool IsSupported => OperatingSystem.IsLinux() && Directory.Exists("/proc/self/fd");

    public static PreviewTerminalOwner? Pin(int pid) => ReadProcessStamp(pid)?.Identity;

    internal sealed record ProcessStamp(PreviewTerminalOwner Identity, int Parent);

    private static ProcessStamp? ReadProcessStamp(int pid)
    {
        if (!IsSupported || pid <= 0) return null;
        try
        {
            var stat = ReadSmall($"/proc/{pid}/stat", 4096);
            if (stat is null) return null;
            var endOfName = stat.LastIndexOf(") ", StringComparison.Ordinal);
            if (endOfName < 0) return null;
            var fields = stat[(endOfName + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields.Length > 19 && fields[0] is not ("Z" or "X") &&
                int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var parent) &&
                ulong.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out var started)
                ? new(new(pid, started), parent) : null;
        }
        catch (Exception error) when (Expected(error)) { return null; }
    }

    public static IReadOnlyList<LocalPreviewPort> Discover(PreviewTerminalOwner root, string checkout,
        CancellationToken ct = default)
    {
        var result = new List<LocalPreviewPort>();
        if (Pin(root.Pid) != root || !Path.IsPathFullyQualified(checkout) || !Directory.Exists(checkout))
            return result;
        checkout = Path.TrimEndingDirectorySeparator(Path.GetFullPath(checkout));
        var sockets = ReadListeners(root.Pid);
        if (sockets.Count == 0) return result;

        foreach (var process in ReadTree(root, ct))
        {
            ct.ThrowIfCancellationRequested();
            if (!RunsInCheckout(process, checkout)) continue;
            foreach (var inode in ReadSocketDescriptors(process.Pid, ct))
            {
                if (result.Count == 32) break;
                if (sockets.TryGetValue(inode, out var endpoint) && IsExactlyLoopback(endpoint.Address) &&
                    HasExclusiveEndpoint(sockets, inode, endpoint) && Pin(process.Pid) == process &&
                    !result.Any(item => item.Inode == inode))
                    result.Add(new(root, process, checkout, endpoint.Address, endpoint.Port, inode));
            }
        }

        return Pin(root.Pid) != root ? [] : result.OrderBy(port => port.Port).ThenBy(port => port.Url, StringComparer.Ordinal).ToArray();
    }

    public static bool IsCurrent(LocalPreviewPort proof, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (Pin(proof.Root.Pid) != proof.Root || Pin(proof.Process.Pid) != proof.Process ||
            !BelongsToOwner(proof.Process, proof.Root, ReadProcessStamp, ct) || !RunsInCheckout(proof.Process, proof.Checkout) ||
            !ReadSocketDescriptors(proof.Process.Pid, ct).Contains(proof.Inode)) return false;
        var sockets = ReadListeners(proof.Root.Pid);
        return sockets.TryGetValue(proof.Inode, out var endpoint) && endpoint.Port == proof.Port &&
            endpoint.Address.Equals(proof.Address) && HasExclusiveEndpoint(sockets, proof.Inode, endpoint) &&
            Pin(proof.Process.Pid) == proof.Process && Pin(proof.Root.Pid) == proof.Root;
    }

    private static bool HasExclusiveEndpoint(Dictionary<ulong, IPEndPoint> sockets, ulong inode, IPEndPoint owned) =>
        !sockets.Any(entry => entry.Key != inode && entry.Value.Port == owned.Port &&
            (entry.Value.Address.Equals(owned.Address) || entry.Value.Address.Equals(IPAddress.Any) ||
                entry.Value.Address.Equals(IPAddress.IPv6Any) ||
                entry.Value.Address.IsIPv4MappedToIPv6 && entry.Value.Address.MapToIPv4().Equals(owned.Address)));

    internal static bool BelongsToOwner(PreviewTerminalOwner process, PreviewTerminalOwner root,
        Func<int, ProcessStamp?> read, CancellationToken ct)
    {
        // After discovery, validate only the pinned process's ancestor chain.
        // The idle liveness check never walks the machine's process table.
        var current = process;
        var visited = new HashSet<int>();
        while (visited.Count < MaxProcesses && visited.Add(current.Pid))
        {
            ct.ThrowIfCancellationRequested();
            if (read(current.Pid) is not { } child || child.Identity != current) return false;
            if (current == root) return true;
            if (read(child.Parent)?.Identity is not { } parent ||
                !CanBelongToParent(child.Identity, parent)) return false;
            current = parent;
        }
        return false;
    }

    private static IEnumerable<PreviewTerminalOwner> ReadTree(PreviewTerminalOwner root, CancellationToken ct)
    {
        var rootChildren = ReadChildren(root.Pid);
        // Some Linux kernels/sandboxes omit the optional task/children file.
        // Fall back once to bounded process parent/start identifiers, never
        // inspect an unrelated process's file descriptors or send any probes.
        var tree = rootChildren is null ? ReadParentIndex(ct) : null;
        return ReadTreeFromSnapshot(root, ReadProcessStamp, Children, ct);

        int[] Children(int pid) => tree is not null ? tree.GetValueOrDefault(pid) ?? [] :
            pid == root.Pid ? rootChildren ?? [] : ReadChildren(pid) ?? [];
    }

    internal static IEnumerable<PreviewTerminalOwner> ReadTreeFromSnapshot(PreviewTerminalOwner root,
        Func<int, ProcessStamp?> read, Func<int, int[]> childrenFor, CancellationToken ct)
    {
        var visited = new HashSet<int>();
        var queue = new Queue<PreviewTerminalOwner>();
        queue.Enqueue(root);
        while (queue.TryDequeue(out var process) && visited.Count < MaxProcesses)
        {
            ct.ThrowIfCancellationRequested();
            if (!visited.Add(process.Pid) || read(process.Pid)?.Identity != process) continue;
            var children = childrenFor(process.Pid);
            if (read(process.Pid)?.Identity != process) continue;
            yield return process;
            foreach (var child in children)
                if (queue.Count + visited.Count < MaxProcesses && !visited.Contains(child) &&
                    read(child) is { } pinned && pinned.Parent == process.Pid &&
                    CanBelongToParent(pinned.Identity, process))
                    queue.Enqueue(pinned.Identity);
        }
    }

    // A child cannot predate the current incarnation of its parent.
    // Equal ticks are valid because the process clock has limited granularity.
    private static bool CanBelongToParent(PreviewTerminalOwner child, PreviewTerminalOwner parent) =>
        child.StartTicks >= parent.StartTicks;

    private static int[]? ReadChildren(int pid)
    {
        try
        {
            var value = ReadSmall($"/proc/{pid}/task/{pid}/children", 4096);
            return value?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Take(MaxProcesses).Select(part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var child)
                    ? child : 0).Where(child => child > 0).ToArray();
        }
        catch (Exception error) when (Expected(error)) { return null; }
    }

    private static Dictionary<int, int[]>? ReadParentIndex(CancellationToken ct)
    {
        try
        {
            var entries = Directory.EnumerateDirectories("/proc").Take(4097).ToArray();
            if (entries.Length > 4096) return null;
            var stamps = new List<ProcessStamp>();
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (int.TryParse(Path.GetFileName(entry), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) &&
                    ReadProcessStamp(pid) is { } stamp) stamps.Add(stamp);
            }
            return stamps.GroupBy(stamp => stamp.Parent).ToDictionary(group => group.Key,
                group => group.Select(stamp => stamp.Identity.Pid).ToArray());
        }
        catch (Exception error) when (Expected(error)) { return null; }
    }

    private static bool RunsInCheckout(PreviewTerminalOwner owner, string checkout)
    {
        try
        {
            var directory = new DirectoryInfo($"/proc/{owner.Pid}/cwd").LinkTarget;
            return directory is not null && Path.IsPathFullyQualified(directory) &&
                !directory.EndsWith(" (deleted)", StringComparison.Ordinal) &&
                ProjectWorkspace.ContainsFolder(checkout, directory);
        }
        catch (Exception error) when (Expected(error)) { return false; }
    }

    private static HashSet<ulong> ReadSocketDescriptors(int pid, CancellationToken ct)
    {
        var sockets = new HashSet<ulong>();
        try
        {
            foreach (var path in Directory.EnumerateFileSystemEntries($"/proc/{pid}/fd").Take(MaxDescriptors))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var target = new FileInfo(path).LinkTarget;
                    if (target is { Length: > 9 } && target.StartsWith("socket:[", StringComparison.Ordinal) &&
                        target[^1] == ']' && ulong.TryParse(target.AsSpan(8, target.Length - 9),
                            NumberStyles.None, CultureInfo.InvariantCulture, out var inode))
                        sockets.Add(inode);
                }
                catch (Exception error) when (Expected(error)) { }
            }
        }
        catch (Exception error) when (Expected(error)) { }
        return sockets;
    }

    private static Dictionary<ulong, IPEndPoint> ReadListeners(int pid)
    {
        var sockets = new Dictionary<ulong, IPEndPoint>();
        foreach (var name in new[] { "tcp", "tcp6" })
        {
            try
            {
                var table = ReadSmall($"/proc/{pid}/net/{name}", 256 * 1024);
                if (table is null) return [];
                foreach (var line in table.Split('\n'))
                {
                    var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (sockets.Count >= MaxListeners) return [];
                    if (fields.Length < 10 || fields[3] != "0A" ||
                        !ulong.TryParse(fields[9], NumberStyles.None, CultureInfo.InvariantCulture, out var inode) ||
                        !TryParseListener(fields[1], out var endpoint)) continue;
                    sockets.TryAdd(inode, endpoint!);
                }
            }
            catch (FileNotFoundException) when (name == "tcp6") { } // Kernel does not expose IPv6.
            catch (Exception error) when (Expected(error)) { return []; }
        }
        return sockets;
    }

    internal static bool TryParseLocalListener(string value, out IPEndPoint? endpoint)
    {
        if (TryParseListener(value, out endpoint) && IsExactlyLoopback(endpoint!.Address)) return true;
        endpoint = null;
        return false;
    }

    internal static bool IsExactlyLoopback(IPAddress address) => address.AddressFamily == AddressFamily.InterNetwork
        ? IPAddress.IsLoopback(address) : address.Equals(IPAddress.IPv6Loopback);

    private static bool TryParseListener(string value, out IPEndPoint? endpoint)
    {
        endpoint = null;
        var colon = value.IndexOf(':');
        if (colon is not (8 or 32) || value.Length != colon + 5 ||
            !value.AsSpan(0, colon).ToArray().All(char.IsAsciiHexDigit) ||
            !int.TryParse(value.AsSpan(colon + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var port) || port == 0)
            return false;
        var bytes = Convert.FromHexString(value.AsSpan(0, colon));
        if (BitConverter.IsLittleEndian)
            for (var offset = 0; offset < bytes.Length; offset += 4) Array.Reverse(bytes, offset, 4);
        endpoint = new(new IPAddress(bytes), port);
        return true;
    }

    private static string? ReadSmall(string path, int limit)
    {
        using var stream = File.OpenRead(path);
        using var reader = new StreamReader(stream);
        var buffer = new char[limit + 1];
        var count = reader.ReadBlock(buffer, 0, buffer.Length);
        return count > limit ? null : new string(buffer, 0, count);
    }

    private static bool Expected(Exception error) =>
        error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException;
}
