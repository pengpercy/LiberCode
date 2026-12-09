using System.ComponentModel;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private static readonly ProviderModelVersionCache ModelChannels = new();

    internal static (string Prefix, string Package)? ResolveHomebrewModelChannel(ProviderDriverKind driver, string realPath)
    {
        // Ownership follows the resolved executable, not a same-name package
        // on PATH or a global latest version from a different distribution.
        foreach (var (segment, cask) in new[] { ("/Caskroom/", true), ("/Cellar/", false) })
        {
            var position = realPath.IndexOf(segment, StringComparison.Ordinal);
            if (position <= 0) continue;
            var prefix = realPath[..position];
            if (prefix is not ("/opt/homebrew" or "/usr/local")) return null;
            var parts = realPath[(position + segment.Length)..].Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || parts.Any(part => part is "." or "..")) return null;
            var package = parts[0];
            var executable = parts[^1];
            if (driver == ProviderDriverKind.Claude && cask && package is ("claude-code" or "claude-code@latest") && executable == "claude" ||
                driver == ProviderDriverKind.Codex && package == "codex" &&
                executable is ("codex" or "codex-aarch64-apple-darwin" or "codex-x86_64-apple-darwin"))
                return (prefix, package);
            return null;
        }
        return null;
    }

    internal static Version? ParseHomebrewChannelVersion(string json, string package, bool cask)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var entries = Field(document.RootElement, cask ? "casks" : "formulae");
            if (entries.ValueKind != JsonValueKind.Array) return null;
            foreach (var item in entries.EnumerateArray())
            {
                if (Text(item, cask ? "token" : "name") != package) continue;
                var version = cask ? Text(item, "version").Split(',', 2)[0] : Text(Field(item, "versions"), "stable");
                return ProviderManifestSnapshot.StableVersion(version);
            }
        }
        catch (JsonException) { }
        return null;
    }

    private static async Task<ProviderModelUpdateChannel?> ReadModelUpdateChannelAsync(
        ProviderDriverKind driver, ProviderLaunch launch, CancellationToken ct)
    {
        if (!OperatingSystem.IsMacOS() || launch.Remote is not null ||
            driver is not (ProviderDriverKind.Claude or ProviderDriverKind.Codex)) return null;
        try
        {
            ct.ThrowIfCancellationRequested();
            var executable = new FileInfo(launch.Executable);
            var resolved = executable.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? executable.FullName;
            if (ResolveHomebrewModelChannel(driver, resolved) is not { } owner) return null;
            var cask = resolved.Contains("/Caskroom/", StringComparison.Ordinal);
            var key = new ProviderModelChannelKey(owner.Prefix, owner.Package, cask);
            var brew = Path.Combine(owner.Prefix, "bin", "brew");
            if (!File.Exists(brew)) return null;
            var version = await ModelChannels.GetAsync(key, () => ProbeModelChannelAsync(key, brew), ct,
                staleFallback: true).ConfigureAwait(false);
            return version is null ? null : new(owner.Package, version.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static async Task<ProviderModelVersionObservation> ProbeModelChannelAsync(ProviderModelChannelKey owner, string brew)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var token = timeout.Token;
        var sourceConfirmed = false;
        try
        {
            var safeLaunch = new ProviderLaunch(brew, [], new Dictionary<string, string>
            {
                ["HOMEBREW_NO_AUTO_UPDATE"] = "1", ["HOMEBREW_NO_ANALYTICS"] = "1", ["HOMEBREW_NO_INSTALL_CLEANUP"] = "1"
            });
            var prefix = await RunAsync(safeLaunch, ["--prefix"], token).ConfigureAwait(false);
            if (prefix.ExitCode != 0 || prefix.Output.Trim().TrimEnd('/') != owner.Prefix) return default;
            sourceConfirmed = true;
            var info = await RunAsync(safeLaunch, ["info", "--json=v2", owner.IsCask ? "--cask" : "--formula", owner.Package], token)
                .ConfigureAwait(false);
            var version = info.ExitCode == 0 ? ParseHomebrewChannelVersion(info.Output, owner.Package, owner.IsCask) : null;
            return new(true, version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or ArgumentException
            or OperationCanceledException)
        {
            return new(sourceConfirmed, null);
        }
    }
}
