using System.ComponentModel;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    // Bundled model-manifest.json, T3 82eacef9. The CLI's actual Codex inventory
    // still wins when a deployment already exposes one of these models.
    private static readonly ProviderModelUpdateRequirement[] CodexModelUpdateRequirements =
    [
        new("gpt-6.1-sol", "GPT-6.1 Sol", "0.153.0"),
        new("gpt-6-astra", "GPT-6 Astra", "0.153.0"),
        new("gpt-6-luna", "GPT-6 Luna", "0.155.0")
    ];

    internal static IReadOnlyList<ProviderModelUpdateRequirement> GetProviderModelUpdateRequirements(
        ProviderDriverKind driver, Version? installed, IReadOnlyList<ModelDescriptor> reported,
        IReadOnlyList<ProviderManifestModel>? live = null)
    {
        if (installed is null) return [];
        if (live is not null)
        {
            var reportedIds = reported.Select(model => ModelFamily(driver, model.Id)).ToHashSet(StringComparer.Ordinal);
            return live.Where(entry => !entry.Legacy && entry.Minimum is { } min && installed < min &&
                    (driver != ProviderDriverKind.Codex || !reportedIds.Contains(entry.Id)))
                .Select(entry => new ProviderModelUpdateRequirement(entry.Id, entry.Label, entry.Minimum!.ToString())).ToArray();
        }
        if (driver == ProviderDriverKind.Claude)
            return ClaudeCatalog.Where(entry => !entry.IsLegacy && entry.MinimumVersion.Length > 0 && !SupportedBy(entry, installed))
                .Select(entry => new ProviderModelUpdateRequirement(entry.Id, entry.Label, entry.MinimumVersion)).ToArray();
        if (driver != ProviderDriverKind.Codex) return [];
        var discovered = reported.Select(model => ModelFamily(driver, model.Id))
            .ToHashSet(StringComparer.Ordinal);
        return CodexModelUpdateRequirements
            .Where(entry => !discovered.Contains(entry.Slug) && installed < Version.Parse(entry.MinimumVersion)).ToArray();
    }

    private static async Task<Version?> ReadCliModelCompatibilityVersionAsync(
        ProviderDriverKind driver, ProviderLaunch launch, CancellationToken ct)
    {
        using var versionCheck = CancellationTokenSource.CreateLinkedTokenSource(ct);
        versionCheck.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var result = await RunAsync(launch, ["--version"], versionCheck.Token);
            return result.ExitCode == 0 ? ParseCliModelCompatibilityVersion(driver, result.Output) : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            // Discovery is authoritative even when optional release metadata is unavailable.
            return null;
        }
    }

    internal static Version? ParseCliModelCompatibilityVersion(ProviderDriverKind driver, string output)
    {
        // Both supported CLIs report a stable triple. Unknown or prerelease
        // versions deliberately do not produce a possibly incorrect upgrade notice.
        var pattern = driver == ProviderDriverKind.Codex
            ? @"^\s*(?:codex(?:-cli)?\s+)?v?(\d+\.\d+\.\d+)(?:\s|$)"
            : @"^\s*v?(\d+\.\d+\.\d+)(?:\s|$)";
        var match = Regex.Match(output, pattern);
        return match.Success && Version.TryParse(match.Groups[1].Value, out var version) ? version : null;
    }
}
