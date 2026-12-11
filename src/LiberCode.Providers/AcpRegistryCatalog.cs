using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed record AcpRegistryAgent(string Id, string Name, string Version, string Description,
    IReadOnlyList<AcpRegistryDistribution> Distributions);

public sealed record AcpRegistryDistribution(string Kind, string Package, string Archive, string Command,
    string Sha256, string[] Arguments, Dictionary<string, string> Environment);

internal sealed record AcpRegistryReceipt(string DirectoryName, string RelativeCommand, bool UseNode,
    string[] Arguments, Dictionary<string, string> Environment);

[JsonSerializable(typeof(AcpRegistryReceipt))]
internal partial class AcpRegistryJson : JsonSerializerContext;

public sealed partial class ProviderSetup
{
    private static readonly Uri RegistryUrl = new("https://cdn.agentclientprotocol.com/registry/v1/latest/registry.json");
    private static readonly HttpClient RegistryHttp = new(new HttpClientHandler { AllowAutoRedirect = false });
    private static readonly SemaphoreSlim RegistryInstallGate = new(1);
    private const long MaxRegistryDownload = 512L * 1024 * 1024;
    private const long MaxExtractedBytes = 1024L * 1024 * 1024;
    private string RegistryInstallRoot => Path.Combine(dataDirectory, "acp-registry");

    public async Task<IReadOnlyList<AcpRegistryAgent>> ReadRegistryAsync(CancellationToken ct)
    {
        using var response = await RegistryGetAsync(RegistryUrl, ct);
        await using var content = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        await CopyRegistryBytesAsync(content, buffer, 4 * 1024 * 1024, ct);
        buffer.Position = 0;
        using var doc = await JsonDocument.ParseAsync(buffer, cancellationToken: ct);
        return ParseRegistry(doc.RootElement, RegistryPlatform());
    }

    private static string RegistryPlatform()
    {
        var architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x86_64", Architecture.Arm64 => "aarch64", _ => ""
        };
        if (architecture.Length == 0) return "";
        var os = OperatingSystem.IsMacOS() ? "darwin" : OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : "";
        if (os.Length == 0) return "";
        return $"{os}-{architecture}";
    }

    internal static IReadOnlyList<AcpRegistryAgent> ParseRegistry(JsonElement root, string platform)
    {
        var list = Field(root, "agents");
        if (list.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Invalid ACP Registry catalogue.");
        var agents = new List<AcpRegistryAgent>();
        foreach (var item in list.EnumerateArray())
        {
            var id = Text(item, "id");
            var name = Text(item, "name").Trim();
            var version = Text(item, "version");
            if (name.Length == 0 || !RegistryToken().IsMatch(id) || !RegistryToken().IsMatch(version)) continue;
            var distribution = Field(item, "distribution");
            var variants = new List<AcpRegistryDistribution>();
            var platformBinary = Field(Field(distribution, "binary"), platform);
            if (platformBinary.ValueKind != JsonValueKind.Object && platform.StartsWith("linux-", StringComparison.Ordinal))
                platformBinary = Field(Field(distribution, "binary"), platform + "-musl");
            if (platformBinary.ValueKind == JsonValueKind.Object && TryRegistryUri(Text(platformBinary, "archive"), out _)
                && Text(platformBinary, "cmd").Length > 0)
                variants.Add(ReadRegistryDistribution(platformBinary, "binary"));
            foreach (var kind in new[] { "npx", "uvx" })
            {
                var package = Field(distribution, kind);
                var spec = Text(package, "package");
                if ((kind == "npx" ? NpmSpec() : UvSpec()).IsMatch(spec))
                    variants.Add(ReadRegistryDistribution(package, kind));
            }
            if (variants.Count > 0)
                agents.Add(new(id, name, version, Text(item, "description"), variants));
        }
        return agents.DistinctBy(agent => agent.Id).OrderBy(agent => agent.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static AcpRegistryDistribution ReadRegistryDistribution(JsonElement value, string kind)
    {
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Field(value, "env") is { ValueKind: JsonValueKind.Object } env)
            foreach (var pair in env.EnumerateObject())
                if (EnvironmentName().IsMatch(pair.Name) && pair.Value.ValueKind == JsonValueKind.String
                    && pair.Value.GetString() is { Length: <= 4096 } secret && !secret.Contains('\0'))
                    environment[pair.Name] = secret;
        var args = Field(value, "args");
        var arguments = args.ValueKind == JsonValueKind.Array
            ? args.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null)
                .OfType<string>().Where(item => !item.Contains('\0')).Take(64).ToArray() : [];
        return new(kind, Text(value, "package"), Text(value, "archive"), Text(value, "cmd"), Text(value, "sha256"), arguments, environment);
    }

    public Task InstallRegistryAgentAsync(AcpRegistryAgent agent, AcpRegistryDistribution distribution, CancellationToken ct) =>
        InstallRegistryAgentAsync(agent, distribution, (contents, token) => InstallRegistryDistributionAsync(agent.Id, distribution, contents, token), ct);

    internal async Task InstallRegistryAgentAsync(AcpRegistryAgent agent, AcpRegistryDistribution distribution,
        Func<string, CancellationToken, Task<(string Executable, bool UseNode)>> installDistribution, CancellationToken ct)
    {
        if (!agent.Distributions.Contains(distribution)) throw new InvalidDataException("Unknown ACP distribution.");
        var root = RegistryVersionRoot(agent.Id, agent.Version, distribution.Kind);
        await RegistryInstallGate.WaitAsync(ct);
        try
        {
            if (ReadRegistryLaunch(root) is not null) return;
            Directory.CreateDirectory(root);
            var directoryName = Guid.NewGuid().ToString("N");
            var contents = Path.Combine(root, directoryName);
            Directory.CreateDirectory(contents);
            var receiptPath = Path.Combine(root, "install.json");
            var pendingReceipt = receiptPath + "." + directoryName;
            var committed = false;
            try
            {
                var (executable, useNode) = await installDistribution(contents, ct);
                ct.ThrowIfCancellationRequested();
                var receipt = new AcpRegistryReceipt(directoryName, Path.GetRelativePath(contents, executable), useNode,
                    distribution.Arguments, distribution.Environment);
                var json = JsonSerializer.Serialize(receipt, AcpRegistryJson.Default.AcpRegistryReceipt);
                await File.WriteAllTextAsync(pendingReceipt, json, ct);
                ct.ThrowIfCancellationRequested();
                File.Move(pendingReceipt, receiptPath, overwrite: true);
                committed = true;
            }
            finally
            {
                if (File.Exists(pendingReceipt)) File.Delete(pendingReceipt);
                if (!committed) Directory.Delete(contents, recursive: true);
            }
        }
        finally { RegistryInstallGate.Release(); }
    }

    private static async Task<(string Executable, bool UseNode)> InstallRegistryDistributionAsync(string agentId,
        AcpRegistryDistribution distribution, string contents, CancellationToken ct) => distribution.Kind switch
    {
        "binary" => (await InstallRegistryBinaryAsync(distribution, contents, ct), false),
        "npx" => await InstallRegistryNpmAsync(agentId, distribution.Package, contents, ct),
        "uvx" => (await InstallRegistryUvAsync(agentId, distribution.Package, contents, ct), false),
        _ => throw new InvalidDataException("Unknown ACP distribution.")
    };

    private string RegistryVersionRoot(string id, string version, string distribution)
    {
        if (!RegistryToken().IsMatch(id) || !RegistryToken().IsMatch(version) || distribution is not ("binary" or "npx" or "uvx"))
            throw new InvalidDataException("Invalid ACP Registry install identity.");
        return Path.Combine(RegistryInstallRoot, id, version, distribution);
    }

    private ProviderLaunch? CreateRegistryLaunch(ProviderConfiguration config)
    {
        if (config.RegistryVersion.Length == 0 || config.RegistryDistribution.Length == 0) return null;
        var launch = ReadRegistryLaunch(RegistryVersionRoot(config.RegistryAgentId, config.RegistryVersion, config.RegistryDistribution));
        if (launch is null) return null;
        if (config.BinaryPath.Length > 0 && !string.Equals(config.BinaryPath, launch.Executable, StringComparison.Ordinal))
        {
            var executable = FindCommand(config.BinaryPath);
            if (executable is null) return null;
            launch = launch with { Executable = executable };
        }
        return launch with { Arguments = [.. launch.Arguments, .. ParseArguments(config.LaunchArguments)] };
    }

    private static ProviderLaunch? ReadRegistryLaunch(string root)
    {
        var path = Path.Combine(root, "install.json");
        if (!File.Exists(path)) return null;
        var receipt = JsonSerializer.Deserialize(File.ReadAllText(path), AcpRegistryJson.Default.AcpRegistryReceipt);
        if (receipt is null || !Guid.TryParseExact(receipt.DirectoryName, "N", out _)) return null;
        var directory = Path.Combine(root, receipt.DirectoryName);
        var command = Within(directory, receipt.RelativeCommand);
        if (!File.Exists(command)) return null;
        var environment = new Dictionary<string, string>(receipt.Environment) { ["PATH"] = SearchPath };
        if (!receipt.UseNode) return IsExecutable(command) ? new ProviderLaunch(command, receipt.Arguments, environment) : null;
        var node = FindCommand("node");
        return node is null ? null : new ProviderLaunch(node, [command, .. receipt.Arguments], environment);
    }

    private static async Task<string> InstallRegistryBinaryAsync(AcpRegistryDistribution distribution, string root, CancellationToken ct)
    {
        if (!TryRegistryUri(distribution.Archive, out var uri)) throw new InvalidDataException("Invalid ACP download URL.");
        var archive = Path.Combine(root, ".download");
        var command = Within(root, distribution.Command);
        try
        {
            using var response = await RegistryGetAsync(uri!, ct);
            await using (var download = await response.Content.ReadAsStreamAsync(ct))
            await using (var file = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                await CopyRegistryBytesAsync(download, file, MaxRegistryDownload, ct);
            await using (var file = File.OpenRead(archive))
            {
                if (distribution.Sha256.Length > 0)
                {
                    var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, ct));
                    if (!hash.Equals(distribution.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("ACP archive SHA-256 checksum mismatch.");
                    file.Position = 0;
                }
                var magic = new byte[4];
                await file.ReadExactlyAsync(magic, ct);
                file.Position = 0;
                if (magic.AsSpan().SequenceEqual("PK\u0003\u0004"u8)) await ExtractRegistryZipAsync(file, root, ct);
                else if (magic[0] == 0x1f && magic[1] == 0x8b)
                {
                    await using var gzip = new GZipStream(file, CompressionMode.Decompress, leaveOpen: true);
                    await ExtractRegistryTarAsync(gzip, root, ct);
                }
                else if (magic.AsSpan(0, 3).SequenceEqual("BZh"u8))
                    await ExtractRegistryBzipAsync(archive, root, ct);
                else if (uri!.AbsolutePath.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
                    await ExtractRegistryTarAsync(file, root, ct);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(command)!);
                    await using var target = File.Create(command);
                    await CopyRegistryBytesAsync(file, target, MaxRegistryDownload, ct);
                }
            }
            if (!File.Exists(command)) throw new InvalidDataException("The listed ACP executable is missing from the archive.");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(command, File.GetUnixFileMode(command) | UnixFileMode.UserExecute);
            return command;
        }
        finally { File.Delete(archive); }
    }

    internal static async Task ExtractRegistryZipAsync(Stream archive, string root, CancellationToken ct)
    {
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read);
        long remaining = MaxExtractedBytes;
        foreach (var entry in zip.Entries)
        {
            if ((entry.ExternalAttributes >> 16 & 0xf000) == 0xa000) throw new InvalidDataException("ACP archive contains an unsupported link.");
            var path = Within(root, entry.FullName);
            if (entry.Name.Length == 0) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var stream = await entry.OpenAsync(ct);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            remaining -= await CopyRegistryBytesAsync(stream, output, remaining, ct);
            if (!OperatingSystem.IsWindows() && (entry.ExternalAttributes >> 16 & 0x49) != 0)
                File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
        }
    }

    private static async Task ExtractRegistryTarAsync(Stream archive, string root, CancellationToken ct)
    {
        using var tar = new TarReader(archive, leaveOpen: true);
        long remaining = MaxExtractedBytes;
        while (await tar.GetNextEntryAsync(cancellationToken: ct) is { } entry)
        {
            if (entry.Name is "." or "./") continue;
            var path = Within(root, entry.Name);
            if (entry.EntryType == TarEntryType.Directory) { Directory.CreateDirectory(path); continue; }
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile))
                throw new InvalidDataException("ACP archive contains an unsupported entry.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            if (entry.DataStream is { } data) remaining -= await CopyRegistryBytesAsync(data, output, remaining, ct);
            if (!OperatingSystem.IsWindows() && entry.Mode.HasFlag(UnixFileMode.UserExecute))
                File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
        }
    }

    private static async Task ExtractRegistryBzipAsync(string archive, string root, CancellationToken ct)
    {
        var executable = FindCommand("bzip2") ?? throw new InvalidOperationException("bzip2 is required for this ACP distribution.");
        using var process = System.Diagnostics.Process.Start(StartInfo(new(executable, [], new Dictionary<string, string>()), ["-dc", archive]))
            ?? throw new InvalidOperationException("Could not start bzip2.");
        var errors = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await ExtractRegistryTarAsync(process.StandardOutput.BaseStream, root, ct);
            await process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, ct);
            await process.WaitForExitAsync(ct);
            await errors;
            if (process.ExitCode != 0) throw new InvalidDataException("Could not decompress the ACP archive.");
        }
        finally { ProviderProcess.Stop(process); }
    }

    private static async Task<(string Command, bool UseNode)> InstallRegistryNpmAsync(string agentId, string spec, string root, CancellationToken ct)
    {
        if (!NpmSpec().IsMatch(spec)) throw new InvalidDataException("ACP needs an exact npm package version.");
        var name = spec[..spec.LastIndexOf('@')];
        var version = spec[(spec.LastIndexOf('@') + 1)..];
        var environment = new Dictionary<string, string> { ["PATH"] = SearchPath };
        var launch = FindNpm(environment);
        var result = await RunAsync(launch, ["install", "--prefix", root, "--no-audit", "--no-fund", "--no-save", "--", spec], ct);
        if (result.ExitCode != 0) throw new InvalidOperationException("npm could not install the ACP package.");
        var package = Within(root, $"node_modules/{name}");
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(package, "package.json"), ct));
        if (Text(manifest.RootElement, "name") != name || Text(manifest.RootElement, "version") != version)
            throw new InvalidDataException("Installed npm package does not match the registry.");
        var bin = Field(manifest.RootElement, "bin");
        var preferred = name.Split('/')[^1];
        var commandName = preferred;
        var commandPath = bin.ValueKind == JsonValueKind.String ? bin.GetString()! : "";
        if (bin.ValueKind == JsonValueKind.Object)
        {
            var entries = bin.EnumerateObject().Where(entry => entry.Value.ValueKind == JsonValueKind.String).ToArray();
            var chosen = entries.FirstOrDefault(entry => entry.Name == preferred);
            if (chosen.Value.ValueKind == JsonValueKind.Undefined) chosen = entries.FirstOrDefault(entry => entry.Name == agentId);
            if (chosen.Value.ValueKind == JsonValueKind.Undefined && entries.Length == 1) chosen = entries[0];
            if (chosen.Value.ValueKind == JsonValueKind.String) { commandName = chosen.Name; commandPath = chosen.Value.GetString()!; }
        }
        if (!RegistryToken().IsMatch(commandName) || commandPath.Length == 0) throw new InvalidDataException("npm package has no unambiguous entry point.");
        var executable = Within(package, commandPath);
        if (!File.Exists(executable)) throw new InvalidDataException("npm package executable is missing.");
        var useNode = OperatingSystem.IsWindows() && !Path.GetExtension(executable).Equals(".exe", StringComparison.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows() && !IsExecutable(executable)) File.SetUnixFileMode(executable, File.GetUnixFileMode(executable) | UnixFileMode.UserExecute);
        return (executable, useNode);
    }

    private static ProviderLaunch FindNpm(Dictionary<string, string> environment)
    {
        if (FindCommand("npm") is { } npm) return new(npm, [], environment);
        if (FindCommand("node") is { } node)
        {
            var npmScript = Path.Combine(Path.GetDirectoryName(node)!, "node_modules", "npm", "bin", "npm-cli.js");
            if (File.Exists(npmScript)) return new(node, [npmScript], environment);
        }
        throw new InvalidOperationException("Node.js and npm are required for this ACP distribution.");
    }

    private static async Task<string> InstallRegistryUvAsync(string agentId, string spec, string root, CancellationToken ct)
    {
        if (!UvSpec().IsMatch(spec)) throw new InvalidDataException("ACP needs an exact Python package version.");
        var uv = FindCommand("uv") ?? throw new InvalidOperationException("uv is required for this ACP distribution.");
        var bin = Path.Combine(root, "bin");
        var environment = new Dictionary<string, string> { ["PATH"] = SearchPath, ["UV_TOOL_DIR"] = Path.Combine(root, "tools"), ["UV_TOOL_BIN_DIR"] = bin };
        var result = await RunAsync(new(uv, [], environment), ["tool", "install", "--", spec], ct);
        if (result.ExitCode != 0 || !Directory.Exists(bin)) throw new InvalidOperationException("uv could not install the ACP package.");
        var installed = Directory.EnumerateFiles(bin).Where(IsExecutable).ToArray();
        var name = spec[..spec.IndexOf("==", StringComparison.Ordinal)];
        return installed.FirstOrDefault(path => Path.GetFileNameWithoutExtension(path) == name)
            ?? installed.FirstOrDefault(path => Path.GetFileNameWithoutExtension(path) == agentId)
            ?? (installed.Length == 1 ? installed[0] : throw new InvalidDataException("Python package has no unambiguous entry point."));
    }

    private static string Within(string root, string entry)
    {
        // A POSIX tar path can be consumed on Windows too. Reject separators and device paths before combining.
        var relative = entry.Replace('\\', '/');
        if (relative.StartsWith('/') || relative.Contains(':') || relative.Split('/').Any(segment => segment == ".."))
            throw new InvalidDataException("ACP archive or manifest contains an unsafe path.");
        var path = Path.GetFullPath(Path.Combine(root, relative));
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("ACP archive entry escapes its install directory.");
        return path;
    }

    private static bool TryRegistryUri(string value, out Uri? uri) => Uri.TryCreate(value, UriKind.Absolute, out uri)
        && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && !uri.IsLoopback;

    private static async Task<HttpResponseMessage> RegistryGetAsync(Uri uri, CancellationToken ct)
    {
        for (var i = 0; i < 6; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("LiberCode-ACP-Registry/1.0");
            var response = await RegistryHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode) return response;
            var location = response.Headers.Location;
            var redirect = (int)response.StatusCode is >= 300 and < 400 && location is not null;
            response.Dispose();
            if (!redirect || !TryRegistryUri(new Uri(uri, location!).AbsoluteUri, out var next))
                throw new HttpRequestException("ACP Registry download failed.", null, response.StatusCode);
            uri = next!;
        }
        throw new HttpRequestException("ACP Registry redirect limit exceeded.");
    }

    private static async Task<long> CopyRegistryBytesAsync(Stream source, Stream destination, long limit, CancellationToken ct)
    {
        var buffer = new byte[65536];
        long length = 0;
        int count;
        while ((count = await source.ReadAsync(buffer, ct)) != 0)
        {
            length += count;
            if (length > limit) throw new InvalidDataException("ACP download or archive exceeds its size limit.");
            await destination.WriteAsync(buffer.AsMemory(0, count), ct);
        }
        return length;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._+-]{0,110}\z")]
    private static partial Regex RegistryToken();

    [GeneratedRegex(@"\A(?:@[a-z0-9][a-z0-9._-]*/)?[a-z0-9][a-z0-9._-]*@[0-9]+\.[0-9]+\.[0-9]+(?:[-+][a-zA-Z0-9.-]+)?\z")]
    private static partial Regex NpmSpec();

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]*==[0-9]+[A-Za-z0-9.+_-]*\z")]
    private static partial Regex UvSpec();

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]{0,127}\z")]
    private static partial Regex EnvironmentName();
}
