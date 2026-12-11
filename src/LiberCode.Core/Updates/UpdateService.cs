using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("digest")] string? Digest = null);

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
[JsonSerializable(typeof(GitHubReleaseDto))]
public partial class UpdateJsonContext : JsonSerializerContext;

public sealed record AvailableUpdate(
    Version Version,
    string TagName,
    string ReleaseNotes,
    string ReleasePageUrl,
    GitHubReleaseAssetDto? MatchedAsset);

public sealed class UpdateDownloadAlreadyInProgressException() :
    InvalidOperationException("Another official update download is already in progress.")
{
}

public sealed class UpdateService : IDisposable
{
    private const string DefaultReleaseRepository = "pengpercy/LiberCode";
    private static readonly SemaphoreSlim OfficialTransfer = new(1, 1);
    private sealed record OfficialTransferSelection(string Directory, GitHubReleaseAssetDto Asset, string Repository);
    private static readonly Dictionary<string, (OfficialTransferSelection Selection, int Users)> OfficialSelections =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private readonly HttpClient _apiClient;
    private readonly HttpClient _downloadClient;
    private readonly TimeProvider _downloadTime;
    private readonly string _repoSlug;

    public UpdateService(string repoSlug = DefaultReleaseRepository)
        : this(new HttpClientHandler
        {
            UseProxy = true,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        }, repoSlug) { }

    internal UpdateService(HttpMessageHandler handler, string repoSlug = DefaultReleaseRepository)
        : this(handler, TimeProvider.System, repoSlug) { }

    internal UpdateService(HttpMessageHandler handler, TimeProvider downloadTime, string repoSlug = DefaultReleaseRepository)
    {
        _downloadTime = downloadTime;
        _repoSlug = repoSlug;
        _apiClient = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(15) };
        _apiClient.DefaultRequestHeaders.UserAgent.ParseAdd("LiberCode-Updater/1.0");
        _apiClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

        _downloadClient = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromMinutes(10) };
        _downloadClient.DefaultRequestHeaders.UserAgent.ParseAdd("LiberCode-Updater/1.0");
    }

    public async Task<AvailableUpdate?> CheckForUpdateAsync(Version currentVersion, CancellationToken ct = default)
    {
        const int pageSize = 10;
        var url = $"https://api.github.com/repos/{_repoSlug}/releases";
        using var response = await _apiClient.GetAsync($"{url}?per_page={pageSize}", ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var releases = await JsonSerializer.DeserializeAsync(stream, UpdateJsonContext.Default.ListGitHubReleaseDto, ct).ConfigureAwait(false);
        var latest = SelectBestUpdate(releases, currentVersion);
        GitHubReleaseDto? fallback = null;
        // A whole page of drafts, nightly, or invalid tags is not evidence
        // that the repository has no stable release.
        if (latest is null && releases is { Count: >= pageSize } &&
            releases.All(release => !TryReadPublishedStableVersion(release, out _)))
        {
            using var stableResponse = await _apiClient.GetAsync($"{url}/latest", ct).ConfigureAwait(false);
            if (stableResponse.StatusCode == HttpStatusCode.NotFound) return null;
            stableResponse.EnsureSuccessStatusCode();
            await using var stableStream = await stableResponse.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            fallback = await JsonSerializer.DeserializeAsync(stableStream, UpdateJsonContext.Default.GitHubReleaseDto, ct).ConfigureAwait(false);
            if (fallback is not null)
                latest = SelectBestUpdate([fallback], currentVersion);
        }
        if (latest is null) return null;
        var assets = fallback is not null ? fallback.Assets
            : releases!.FirstOrDefault(release => release.TagName == latest.TagName)?.Assets;
        var matching = (assets ?? []).Select(asset => (Asset: asset, Package: UpdatePackage.ForRelease(latest.Version, asset.Name)))
            .Where(item => item.Package?.MatchesCurrentPlatform() == true &&
                AllowsOfficialAssetLocation(latest with { MatchedAsset = item.Asset }))
            .OrderByDescending(item => TryReadSha256(item.Asset.Digest, out _))
            .ThenBy(item => item.Package!.Value.Kind)
            .FirstOrDefault();
        return latest with { MatchedAsset = matching.Asset };
    }

    public static async Task<string?> FindVerifiedCachedAssetAsync(AvailableUpdate update, string destinationDirectory,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!AllowsOfficialAsset(update) || update.MatchedAsset is not { } asset ||
            UpdatePackage.ForRelease(update.Version, asset.Name) is not { } package ||
            !TryReadSha256(asset.Digest, out var expected)) return null;
        var path = Path.Combine(destinationDirectory, asset.Name);
        try
        {
            if (!IsPlainCacheDirectory(destinationDirectory) || !IsPlainCacheFile(path)) return null;
            await using var file = File.OpenRead(path);
            if (file.Length != asset.Size) return null;
            var actual = await SHA256.HashDataAsync(file, ct).ConfigureAwait(false);
            return CryptographicOperations.FixedTimeEquals(expected, actual) && package.MatchesContainer(file, ct) ? path : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public async Task<string> GetOrDownloadOfficialAssetAsync(AvailableUpdate update, string destinationDirectory,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!AllowsOfficialAsset(update) || update.MatchedAsset is not { } asset ||
            UpdatePackage.ForRelease(update.Version, asset.Name) is not { } package)
            throw new ArgumentException("The update asset must match the verified official release.", nameof(update));
        ct.ThrowIfCancellationRequested();
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectory));
        var cacheRoot = Path.GetDirectoryName(directory) ?? directory;
        var selection = new OfficialTransferSelection(directory, asset, _repoSlug);
        lock (OfficialSelections)
        {
            if (OfficialSelections.TryGetValue(cacheRoot, out var active) &&
                (active.Selection.Asset != asset || active.Selection.Repository != _repoSlug ||
                 !OfficialSelections.Comparer.Equals(active.Selection.Directory, directory)))
                throw new UpdateDownloadAlreadyInProgressException();
            OfficialSelections[cacheRoot] = (selection, active.Users + 1);
        }

        try
        {
            // Requests for exactly the same verified artifact can still share
            // the cached copy rather than downloading it a second time.
            await OfficialTransfer.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var cached = await FindVerifiedCachedAssetAsync(update, directory, ct).ConfigureAwait(false);
                if (cached is not null)
                {
                    progress?.Report(100);
                    return cached;
                }
                return await DownloadAssetCoreAsync(asset, directory, progress, ct, package).ConfigureAwait(false);
            }
            finally { OfficialTransfer.Release(); }
        }
        finally
        {
            lock (OfficialSelections)
            {
                var current = OfficialSelections[cacheRoot];
                if (current.Users == 1) OfficialSelections.Remove(cacheRoot);
                else OfficialSelections[cacheRoot] = (current.Selection, current.Users - 1);
            }
        }
    }

    public Task<string> DownloadAssetAsync(GitHubReleaseAssetDto asset, string destinationDirectory,
        IProgress<double>? progress = null, CancellationToken ct = default) =>
        DownloadAssetCoreAsync(asset, destinationDirectory, progress, ct, package: null);

    private async Task<string> DownloadAssetCoreAsync(GitHubReleaseAssetDto asset, string destinationDirectory,
        IProgress<double>? progress, CancellationToken ct, UpdatePackage? package)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsPlainFileName(asset.Name))
            throw new ArgumentException("The update asset must have a plain file name.", nameof(asset));
        if (package is not null)
            PreparePrivateUpdateDirectory(destinationDirectory);
        else Directory.CreateDirectory(destinationDirectory);
        var targetPath = Path.Combine(destinationDirectory, asset.Name);
        if (package is not null && IsUnsafeExistingEntry(targetPath))
            throw new IOException("The update target is not a regular file.");
        // Do not expose a partial download as the finished asset, or truncate
        // a previously downloaded copy when the app is closing.
        var stagingPath = Path.Combine(destinationDirectory, $".libercode-update-{Guid.NewGuid():N}.partial");

        try
        {
            await using (var output = new FileStream(stagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                16 * 1024, useAsync: true))
            {
                const int maxRetries = 3;
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        await DownloadAssetSegmentAsync(asset, package is not null, output, progress, ct).ConfigureAwait(false);
                        break;
                    }
                    catch (Exception failure) when (package is not null && !ct.IsCancellationRequested &&
                        attempt < maxRetries && output.Position < asset.Size && IsTransientDownloadInterruption(failure))
                    {
                        // An untouched staging file retries with no Range. Only
                        // this transfer's own bytes can become the next prefix.
                        await Task.Delay(TimeSpan.FromSeconds(2 << attempt), _downloadTime, ct).ConfigureAwait(false);
                    }
                }
            }

            // Close the HTTP response and staged stream before publishing.
            ct.ThrowIfCancellationRequested();
            if (asset.Digest is not null)
            {
                if (!TryReadSha256(asset.Digest, out var expected)) throw new IOException("The release integrity digest is invalid.");
                await using var source = File.OpenRead(stagingPath);
                var actual = await SHA256.HashDataAsync(source, ct).ConfigureAwait(false);
                if (!CryptographicOperations.FixedTimeEquals(expected, actual))
                    throw new IOException("The update digest does not match release metadata.");
                if (package is { } published && !published.MatchesContainer(source, ct))
                    throw new IOException("The downloaded package does not match its release platform.");
            }
            ct.ThrowIfCancellationRequested();
            if (package is not null && (!IsPlainCacheDirectory(destinationDirectory) || IsUnsafeExistingEntry(targetPath)))
                throw new IOException("The update cache path changed before publication.");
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

    private sealed class IncompleteUpdateResponseException() :
        IOException("The update download ended before its expected length.");

    private static bool IsTransientDownloadInterruption(Exception error) =>
        error is TimeoutException or IncompleteUpdateResponseException
            or HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded }
            or HttpRequestException { StatusCode: null, HttpRequestError: HttpRequestError.ResponseEnded }
            or HttpRequestException { StatusCode: null, InnerException: TimeoutException }
            or OperationCanceledException { InnerException: TimeoutException };

    private async Task DownloadAssetSegmentAsync(GitHubReleaseAssetDto asset, bool official, FileStream output,
        IProgress<double>? progress, CancellationToken ct)
    {
        var from = output.Position;
        var idleLimit = TimeSpan.FromSeconds(60);
        using var stalled = new CancellationTokenSource();
        using var transfer = CancellationTokenSource.CreateLinkedTokenSource(ct, stalled.Token);
        await using var watchdog = _downloadTime.CreateTimer(static state =>
            ((CancellationTokenSource)state!).Cancel(), stalled, idleLimit, Timeout.InfiniteTimeSpan);
        var transferToken = transfer.Token;

        try
        {
            using (var response = await OpenDownloadAsync(asset.DownloadUrl, official, from, transferToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                if (from == 0 && response.StatusCode != HttpStatusCode.OK)
                    throw new IOException("The update response did not contain a complete file.");
                if (from > 0 && (response.StatusCode != HttpStatusCode.PartialContent ||
                    response.Content.Headers.ContentRange is not { } range ||
                    !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                    range.From != from || range.To != asset.Size - 1 || range.Length != asset.Size))
                    throw new IOException("The update response range does not match the requested suffix.");

                watchdog.Change(idleLimit, Timeout.InfiniteTimeSpan);
                var totalBytes = asset.Size > 0 ? asset.Size : response.Content.Headers.ContentLength ?? 0;
                if (asset.Size > 0 && response.Content.Headers.ContentLength is { } declaredLength &&
                    declaredLength != asset.Size - from)
                    throw new IOException("The update content length does not match release metadata.");

                await using var input = await response.Content.ReadAsStreamAsync(transferToken).ConfigureAwait(false);
                var buffer = new byte[16 * 1024];
                var downloaded = from;
                int read;
                while ((read = await input.ReadAsync(buffer, transferToken).ConfigureAwait(false)) > 0)
                {
                    watchdog.Change(idleLimit, Timeout.InfiniteTimeSpan);
                    downloaded += read;
                    if (totalBytes > 0 && downloaded > totalBytes)
                        throw new IOException("The update download exceeded its expected length.");
                    await output.WriteAsync(buffer.AsMemory(0, read), transferToken).ConfigureAwait(false);
                    if (totalBytes > 0)
                        progress?.Report(Math.Clamp((double)downloaded / totalBytes * 100.0, 0, 99));
                }
                watchdog.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                if (totalBytes > 0 && downloaded < totalBytes)
                {
                    transferToken.ThrowIfCancellationRequested();
                    // An official transfer can retry only its own fully written
                    // offset. Never turn a malformed range into a retry.
                    if (official) throw new IncompleteUpdateResponseException();
                    throw new IOException("The update download ended before its expected length.");
                }
            }

            // A cancellation raised while closing the response still wins.
            transferToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException error) when (stalled.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException("Update download made no progress for 60 seconds.", error);
        }
    }

    public static bool TryReadSha256(string? digest, out byte[] bytes)
    {
        bytes = [];
        if (digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return false;
        Span<byte> decoded = stackalloc byte[32];
        if (Convert.FromHexString(digest.AsSpan(7), decoded, out var consumed, out var written) !=
            System.Buffers.OperationStatus.Done || consumed != 64 || written != 32) return false;
        bytes = decoded.ToArray();
        return true;
    }

    public static bool AllowsOfficialReleasePage(AvailableUpdate update) =>
        IsCanonicalTag(update) && IsOfficialGithubPath(update.ReleasePageUrl, $"/{DefaultReleaseRepository}/releases/tag/{update.TagName}");

    public static bool AllowsOfficialAsset(AvailableUpdate update) =>
        AllowsOfficialAssetLocation(update) && TryReadSha256(update.MatchedAsset?.Digest, out _);

    private static bool AllowsOfficialAssetLocation(AvailableUpdate update) =>
        IsCanonicalTag(update) && update.MatchedAsset is { } asset &&
        UpdatePackage.ForRelease(update.Version, asset.Name) is not null &&
        asset.Size > 0 && asset.Size <= 1024L * 1024 * 1024 &&
        IsOfficialGithubPath(asset.DownloadUrl,
            $"/{DefaultReleaseRepository}/releases/download/{update.TagName}/{asset.Name}");

    private async Task<HttpResponseMessage> OpenDownloadAsync(string rawUri, bool restrictRedirects,
        long from, CancellationToken ct)
    {
        var uri = new Uri(rawUri, UriKind.Absolute);
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (from > 0) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, null);
            var result = await _downloadClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!restrictRedirects) return result;
            // Only official HTTPS release-storage hops are allowed. They can carry
            // short-lived query tokens; never include that URL in application diagnostics.
            if (result.RequestMessage?.RequestUri is { } effective && effective != uri && !IsReleaseStorage(effective))
            {
                result.Dispose();
                throw new IOException("The release server redirected outside trusted download storage.");
            }
            if ((int)result.StatusCode is not (301 or 302 or 303 or 307 or 308)) return result;
            var next = result.Headers.Location is { } location ?
                location.IsAbsoluteUri ? location : new Uri(uri, location) : null;
            result.Dispose();
            if (attempt >= 2 || next is null || !IsReleaseStorage(next))
                throw new IOException("The release server redirected outside trusted download storage.");
            uri = next;
        }
    }

    private static bool IsReleaseStorage(Uri uri) =>
        uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    private static bool IsPlainCacheFile(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return (attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) == 0;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool IsUnsafeExistingEntry(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return (attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool IsPlainCacheDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        if (!IsPlainDirectory(directory)) return false;
        // The caller supplies the version directory within its private cache.
        // Only derive one parent; OS-managed ancestors may intentionally alias.
        return directory.Parent is { } parent && IsPlainDirectory(parent);
    }

    private static bool IsPlainDirectory(DirectoryInfo directory) =>
        directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) == 0;

    private static void PreparePrivateUpdateDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        if (directory.Parent is not { } parent)
            throw new IOException("The update cache has no parent.");
        if (parent.LinkTarget is not null || directory.LinkTarget is not null)
            throw new IOException("The update cache cannot be a symbolic link.");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (!IsPlainCacheDirectory(path))
            throw new IOException("The update cache is not a plain directory.");
    }

    public static void PruneOwnedUpdateCache(string cacheRoot, Version installedVersion, DateTimeOffset now)
    {
        var root = new DirectoryInfo(cacheRoot);
        if (!IsPlainDirectory(root)) return;
        // Apply the same x.y == x.y.0 comparison used to select the update.
        var installedKey = CompareKey(installedVersion);
        foreach (var directory in root.EnumerateDirectories())
        {
            if (!IsPlainDirectory(directory) || !Version.TryParse(directory.Name, out var version) ||
                directory.Name != version.ToString()) continue;
            var superseded = CompareKey(version) < installedKey;
            foreach (var file in directory.EnumerateFiles())
            {
                if (!IsPlainDirectory(root) || !IsPlainDirectory(directory)) break;
                if (!IsPlainCacheFile(file.FullName)) continue;
                var partial = file.Name.StartsWith(".libercode-update-", StringComparison.Ordinal) &&
                    file.Name.EndsWith(".partial", StringComparison.Ordinal) &&
                    Guid.TryParseExact(file.Name[18..^8], "N", out _);
                var knownPackage = UpdatePackage.ForRelease(version, file.Name) is not null;
                const string receiptSuffix = InstallAttemptNotice.ReceiptSuffix;
                // The native installer creates advisory receipts only for Mac DMGs.
                // Leave arbitrary files and all other receipt-shaped names alone.
                var macReceipt = file.Name.EndsWith(receiptSuffix, StringComparison.Ordinal) &&
                    UpdatePackage.ForRelease(version, file.Name[..^receiptSuffix.Length]) is { Kind: UpdatePackageKind.MacDiskImage };
                if (!(partial && file.LastWriteTimeUtc < now.UtcDateTime.AddDays(-1)) &&
                    !(superseded && (knownPackage || macReceipt) && file.LastWriteTimeUtc < now.UtcDateTime.AddDays(-7)))
                    continue;
                try { file.Delete(); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static bool IsCanonicalTag(AvailableUpdate update) => IsCanonicalTag(update.TagName, update.Version);

    private static bool IsCanonicalTag(string tag, Version version) =>
        string.Equals(tag, $"v{version}", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(tag, version.ToString(), StringComparison.Ordinal);

    private static bool IsPlainFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name is not ("." or "..") &&
        name.IndexOfAny(['/', '\\', ':']) < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool IsOfficialGithubPath(string value, string expectedPath) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) &&
        url.Scheme == "https" && url.IsDefaultPort && url.Host == "github.com" &&
        url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 &&
        string.Equals(Uri.UnescapeDataString(url.AbsolutePath), expectedPath, StringComparison.OrdinalIgnoreCase);

    public static AvailableUpdate? SelectBestUpdate(
        IReadOnlyList<GitHubReleaseDto>? releases,
        Version currentVersion,
        string? osHint = null,
        Architecture? archHint = null)
    {
        if (releases is null || releases.Count == 0)
            return null;

        var candidates = new List<(Version Version, GitHubReleaseDto Release)>();
        var installed = CompareKey(currentVersion);
        foreach (var rel in releases)
        {
            // Do not let a higher malformed tag hide an offer that the
            // existing canonical release/asset checks would actually allow.
            if (TryReadPublishedStableVersion(rel, out var ver) && CompareKey(ver) > installed)
                candidates.Add((ver, rel));
        }

        if (candidates.Count == 0)
            return null;

        var best = candidates.OrderByDescending(c => c.Version).First();
        var asset = MatchAssetForPlatform(best.Release.Assets, osHint, archHint);
        return new AvailableUpdate(best.Version, best.Release.TagName, best.Release.Body ?? string.Empty, best.Release.HtmlUrl, asset);
    }

    private static bool TryReadPublishedStableVersion(GitHubReleaseDto release, out Version version)
    {
        if (!release.Draft && !release.Prerelease && release.TagName is { } tag &&
            Version.TryParse(tag.TrimStart('v', 'V'), out var parsed) && IsCanonicalTag(tag, parsed))
        {
            version = parsed;
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }

    // An omitted build or revision compares as zero. Compare keys only;
    // canonical tags and asset filenames still use the original version.
    private static Version CompareKey(Version version) =>
        version is { Build: >= 0, Revision: >= 0 } ? version
            : new Version(version.Major, version.Minor, Math.Max(version.Build, 0), 0);

    public static GitHubReleaseAssetDto? MatchAssetForPlatform(
        IReadOnlyList<GitHubReleaseAssetDto>? assets,
        string? osHint = null,
        Architecture? archHint = null)
    {
        if (assets is null || assets.Count == 0)
            return null;

        var arch = archHint ?? RuntimeInformation.ProcessArchitecture;
        if (arch is not (Architecture.Arm64 or Architecture.X64)) return null;
        var isArm = arch == Architecture.Arm64;

        bool isMac = osHint is not null ? osHint.Contains("Darwin", StringComparison.OrdinalIgnoreCase) || osHint.Contains("macOS", StringComparison.OrdinalIgnoreCase) : OperatingSystem.IsMacOS();
        bool isLinux = osHint is not null ? osHint.Contains("Linux", StringComparison.OrdinalIgnoreCase) : OperatingSystem.IsLinux();
        bool isWin = osHint is not null ? osHint.Contains("Windows", StringComparison.OrdinalIgnoreCase) : OperatingSystem.IsWindows();

        if (isMac)
        {
            var token = isArm ? "osx-arm64" : "osx-x64";
            return assets.FirstOrDefault(a => a.Name.Contains(token, StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase))
                   ?? assets.FirstOrDefault(a => a.Name.Contains(token, StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        }

        if (isWin)
        {
            var token = isArm ? "win-arm64" : "win-x64";
            return assets.FirstOrDefault(a => a.Name.Contains(token, StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
        }

        if (!isLinux) return null;
        var linuxToken = isArm ? "aarch64" : "x86_64";
        return assets.FirstOrDefault(a => a.Name.Contains(linuxToken, StringComparison.OrdinalIgnoreCase) && a.Name.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
               ?? assets.FirstOrDefault(a => a.Name.EndsWith(isArm ? "_arm64.deb" : "_amd64.deb", StringComparison.OrdinalIgnoreCase));
    }

    public void Dispose()
    {
        _apiClient.Dispose();
        _downloadClient.Dispose();
    }
}
