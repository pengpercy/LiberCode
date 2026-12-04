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
    private const string DefaultReleaseRepository = "pengpercy/LiberCode";

    private readonly HttpClient _apiClient;
    private readonly HttpClient _downloadClient;
    private readonly string _repoSlug;

    public UpdateService(string repoSlug = DefaultReleaseRepository)
        : this(new HttpClientHandler
        {
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        }, repoSlug) { }

    internal UpdateService(HttpMessageHandler handler, string repoSlug = DefaultReleaseRepository)
    {
        _repoSlug = repoSlug;
        _apiClient = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(15) };
        _apiClient.DefaultRequestHeaders.UserAgent.ParseAdd("LiberCode-Updater/1.0");
        _apiClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        _downloadClient = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromMinutes(10) };
        _downloadClient.DefaultRequestHeaders.UserAgent.ParseAdd("LiberCode-Updater/1.0");
    }

    public async Task<AvailableUpdate?> CheckForUpdateAsync(Version currentVersion, CancellationToken ct = default)
    {
        var url = $"https://api.github.com/repos/{_repoSlug}/releases?per_page=10";
        using var response = await _apiClient.GetAsync(url, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var releases = await JsonSerializer.DeserializeAsync(stream, UpdateJsonContext.Default.ListGitHubReleaseDto, ct).ConfigureAwait(false);
        return SelectBestUpdate(releases, currentVersion, RuntimeInformation.OSDescription, RuntimeInformation.ProcessArchitecture);
    }

    public async Task<string> DownloadAssetAsync(
        GitHubReleaseAssetDto asset,
        string destinationDirectory,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(asset.Name) || asset.Name is "." or ".." ||
            asset.Name.IndexOfAny(['/', '\\', ':']) >= 0 || asset.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("The update asset must have a plain file name.", nameof(asset));
        Directory.CreateDirectory(destinationDirectory);
        var targetPath = Path.Combine(destinationDirectory, asset.Name);
        // Do not expose a partial download as the finished asset, or truncate
        // a previously downloaded copy when the app is closing.
        var stagingPath = Path.Combine(destinationDirectory, $".libercode-update-{Guid.NewGuid():N}.partial");

        try
        {
            using (var response = await _downloadClient.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var totalBytes = response.Content.Headers.ContentLength ?? asset.Size;
                await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var output = new FileStream(stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true);
                var buffer = new byte[16 * 1024];
                long downloaded = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    downloaded += read;
                    if (totalBytes > 0 && downloaded > totalBytes)
                        throw new IOException("The update download exceeded its expected length.");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    if (totalBytes > 0)
                        progress?.Report(Math.Clamp((double)downloaded / totalBytes * 100.0, 0, 99));
                }
                if (totalBytes > 0 && downloaded < totalBytes)
                    throw new IOException("The update download ended before its expected length.");
            }

            // Release the response and both streams before the commit boundary.
            // Closing a response can itself deliver cancellation.
            ct.ThrowIfCancellationRequested();
            File.Move(stagingPath, targetPath, overwrite: true);
        }
        finally
        {
            try { File.Delete(stagingPath); }
            catch (IOException) { /* Best effort; the staged file is never a finished asset. */ }
            catch (UnauthorizedAccessException) { }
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
