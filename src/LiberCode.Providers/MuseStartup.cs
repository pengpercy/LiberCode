using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    public static bool SupportsMuseNativeContinuation(ProviderLaunch launch) =>
        launch.Remote is null && launch.Arguments.Count == 0;

    public static string? MuseNativeResumeScope(string route, ProviderLaunch launch, RuntimeMode runtime,
        InteractionMode interaction, string workspace)
    {
        if (ProviderContinuationScope.PhysicalLocalWorkspace(workspace) is not { } physicalWorkspace) return null;
        // The host must still prove the saved ID. Catalog availability and an
        // account display name do not grant permission to replay native history.
        var names = new[] { "HOME", "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA",
            "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_STATE_HOME" }
            .Concat(Environment.GetEnvironmentVariables().Keys.OfType<string>()
                .Concat(launch.Environment.Keys).Where(key => key.StartsWith("MUSE_", StringComparison.Ordinal)))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var boundary = string.Join('\0', new[] { "muse-native-v1", route, physicalWorkspace, runtime.ToString(), interaction.ToString() }
            .Concat(names.SelectMany(key => new[] { key, launch.Environment.GetValueOrDefault(key) ??
                Environment.GetEnvironmentVariable(key) ?? "" })));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(boundary)));
    }

    public static string? MuseExactCredentialProof(ProviderLaunch launch)
    {
        if (!SupportsMuseNativeContinuation(launch) ||
            !string.IsNullOrEmpty(MuseEnvironmentValue(launch, "MUSE_AUTH_PATH"))) return null;
        var config = MuseEnvironmentValue(launch, "XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(config))
        {
            var home = MuseEnvironmentValue(launch, "HOME");
            if (string.IsNullOrEmpty(home) && OperatingSystem.IsWindows())
                home = MuseEnvironmentValue(launch, "USERPROFILE");
            if (string.IsNullOrEmpty(home) || !Path.IsPathFullyQualified(home)) return null;
            config = Path.Combine(home, ".config");
        }
        if (!Path.IsPathFullyQualified(config)) return null;
        // The SDK's standard auth.json layout can contain the actual inline
        // credential, or only keychain metadata. A label, home or a keychain
        // locator is not credential proof for sending a local transcript.
        const int limit = 65_536;
        var bytes = new byte[limit + 1];
        try
        {
            var path = Path.Combine(config, "muse", "auth.json");
            var file = new FileInfo(path);
            if (!file.Exists || file.LinkTarget is not null || file.Length is <= 0 or > limit) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var count = stream.ReadAtLeast(bytes.AsSpan(), bytes.Length, throwOnEndOfStream: false);
            if (count is <= 0 or > limit) return null;
            using var document = JsonDocument.Parse(bytes.AsMemory(0, count), new JsonDocumentOptions { MaxDepth = 24 });
            if (Field(document.RootElement, "schema_version") is not { ValueKind: JsonValueKind.Number } schema ||
                !schema.TryGetInt32(out var version) || version != 1) return null;
            var meta = Field(Field(document.RootElement, "providers"), "meta");
            if (Text(meta, "storage").Length > 0 || !HasInlineCredential(meta, "api_key"))
                return null;
            return Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, count)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            return null;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }

        static bool HasInlineCredential(JsonElement provider, string field) =>
            Field(provider, field) is { ValueKind: JsonValueKind.String } value &&
            !string.IsNullOrWhiteSpace(value.GetString());
    }

    private static string? MuseEnvironmentValue(ProviderLaunch launch, string key) =>
        launch.Environment.GetValueOrDefault(key) ?? Environment.GetEnvironmentVariable(key);

    internal static ProviderLaunch PrepareMuseLaunch(ProviderLaunch launch)
    {
        if (launch.Remote is not null) return launch;
        const string apiKey = "META_API_KEY";
        // Muse must use its own sign-in, not a parent process's unrelated Meta key.
        // Preserve POSIX spellings so even non-canonical inherited names are removed.
        static bool IsMetaKey(string key) => key.Equals(apiKey, StringComparison.OrdinalIgnoreCase);
        var removed = launch.RemovedEnvironment.Concat(Environment.GetEnvironmentVariables().Keys
            .OfType<string>().Where(IsMetaKey)).Append(apiKey).Distinct(StringComparer.Ordinal).ToArray();
        var environment = new Dictionary<string, string>(launch.Environment.Where(item => !IsMetaKey(item.Key)
                && !item.Key.Equals("MUSE_NO_AUTO_UPDATE", StringComparison.OrdinalIgnoreCase)),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        {
            ["MUSE_NO_AUTO_UPDATE"] = "1"
        };
        return launch with { Environment = environment, RemovedEnvironment = removed };
    }
}
