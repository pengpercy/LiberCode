using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiberCode.Core.Updates;

public static class AppVersionProvider
{
    public static Version GetCurrentVersion(Assembly? assembly = null)
    {
        assembly ??= Assembly.GetEntryAssembly() ?? typeof(AppVersionProvider).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParseVersion(info, out var parsed))
            return parsed;

        return assembly.GetName().Version ?? new Version(0, 1, 0);
    }

    public static bool TryParseVersion(string? raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var clean = raw.Trim();
        if (clean.StartsWith('v') || clean.StartsWith('V'))
            clean = clean[1..];

        var plusIndex = clean.IndexOf('+');
        if (plusIndex >= 0)
            clean = clean[..plusIndex];

        var dashIndex = clean.IndexOf('-');
        if (dashIndex >= 0)
            clean = clean[..dashIndex];

        return Version.TryParse(clean, out version!);
    }
}

public sealed record GitHubReleaseAssetDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("browser_download_url")] string DownloadUrl,
    [property: JsonPropertyName("size")] long Size);

public sealed record GitHubReleaseDto(
    [property: JsonPropertyName("tag_name")] string TagName,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("body")] string? Body,
    [property: JsonPropertyName("html_url")] string HtmlUrl,
    [property: JsonPropertyName("draft")] bool Draft,
    [property: JsonPropertyName("prerelease")] bool Prerelease,
    [property: JsonPropertyName("assets")] List<GitHubReleaseAssetDto>? Assets);

[JsonSerializable(typeof(List<GitHubReleaseDto>))]
[JsonSerializable(typeof(GitHubReleaseDto))]
public partial class UpdateJsonContext : JsonSerializerContext;

public sealed record AvailableUpdate(
    Version Version,
    string TagName,
    string ReleaseNotes,
    string ReleasePageUrl,
    GitHubReleaseAssetDto? MatchedAsset);

public sealed class UpdateService : IDisposable
{
    private readonly HttpClient _apiClient;
    private readonly HttpClient _downloadClient;
    private readonly string _repoSlug;

    public UpdateService(string repoSlug = "libercode/LiberCode")
    {
        _repoSlug = repoSlug;
        var handler = new HttpClientHandler
        {
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };

        _apiClient = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(15) };
        _apiClient.DefaultRequestHeaders.UserAgent.ParseAdd("LiberCode-Updater/1.0");
        _apiClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        _downloadClient = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromMinutes(10) };
        _downloadClient.DefaultRequestHeaders.UserAgent.ParseAdd("LiberCode-Updater/1.0");
    }

    public async Task<AvailableUpdate?> CheckForUpdateAsync(Version currentVersion, CancellationToken ct = default)
    {
        var url = $"https://api.github.com/repos/{_repoSlug}/releases?per_page=10";
        using var response = await _apiClient.GetAsync(url, ct);
        if (!response.IsSuccessStatusCode)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var releases = await JsonSerializer.DeserializeAsync(stream, UpdateJsonContext.Default.ListGitHubReleaseDto, ct);
        return SelectBestUpdate(releases, currentVersion, RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture);
    }

    public async Task<string> DownloadAssetAsync(
        GitHubReleaseAssetDto asset,
        string destinationDirectory,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var targetPath = Path.Combine(destinationDirectory, asset.Name);

        using var response = await _downloadClient.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? asset.Size;
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true);

        var buffer = new byte[16 * 1024];
        long downloaded = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            downloaded += read;
            if (totalBytes > 0)
                progress?.Report(Math.Clamp((double)downloaded / totalBytes * 100.0, 0, 100));
        }

        progress?.Report(100.0);
        return targetPath;
    }

    public static AvailableUpdate? SelectBestUpdate(
        IReadOnlyList<GitHubReleaseDto>? releases,
        Version currentVersion,
        string? osHint = null,
        Architecture? archHint = null)
    {
        if (releases is null || releases.Count == 0)
            return null;

        var candidates = new List<(Version Version, GitHubReleaseDto Release)>();
        foreach (var rel in releases)
        {
            if (rel.Draft || rel.Prerelease)
                continue;
            if (AppVersionProvider.TryParseVersion(rel.TagName, out var ver) && ver > currentVersion)
                candidates.Add((ver, rel));
        }

        if (candidates.Count == 0)
            return null;

        var best = candidates.OrderByDescending(c => c.Version).First();
        var asset = MatchAssetForPlatform(best.Release.Assets, osHint, archHint);
        return new AvailableUpdate(best.Version, best.Release.TagName, best.Release.Body ?? string.Empty, best.Release.HtmlUrl, asset);
    }

    public static GitHubReleaseAssetDto? MatchAssetForPlatform(
        IReadOnlyList<GitHubReleaseAssetDto>? assets,
        string? osHint = null,
        Architecture? archHint = null)
    {
        if (assets is null || assets.Count == 0)
            return null;

        var arch = archHint ?? RuntimeInformation.ProcessArchitecture;
        var isArm = arch == Architecture.Arm64;

        bool isMac = osHint is not null ? osHint.Contains("Darwin", StringComparison.OrdinalIgnoreCase) || osHint.Contains("macOS", StringComparison.OrdinalIgnoreCase) : OperatingSystem.IsMacOS();
        bool isWin = osHint is not null ? osHint.Contains("Windows", StringComparison.OrdinalIgnoreCase) : OperatingSystem.IsWindows();

        if (isMac)
        {
            var token = isArm ? "osx-arm64" : "osx-x64";
            return assets.FirstOrDefault(a => a.Name.Contains(token, StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                   ?? assets.FirstOrDefault(a => a.Name.Contains(token, StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase));
        }

        if (isWin)
        {
            var token = isArm ? "win-arm64" : "win-x64";
            return assets.FirstOrDefault(a => a.Name.Contains(token, StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        }

        var linuxToken = isArm ? "aarch64" : "x86_64";
        return assets.FirstOrDefault(a => a.Name.Contains(linuxToken, StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
               ?? assets.FirstOrDefault(a => a.Name.EndsWith(".deb", StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        _apiClient.Dispose();
        _downloadClient.Dispose();
    }
}
