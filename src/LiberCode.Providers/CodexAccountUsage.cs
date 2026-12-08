using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.Providers;

public enum AccountUsageReadStatus
{
    Ready, UnsupportedRoute, ExecutableUnavailable, IdentityUnavailable, IdentityChanged, SnapshotUnavailable, ReadFailed
}

public enum AccountUsageWindowKind { Primary, Secondary, Individual }

public sealed record AccountUsageWindow(AccountUsageWindowKind Kind, decimal? Percent, int? DurationMinutes, DateTimeOffset? ResetAt);

/// <summary>Observed account windows only; never a source of automatic conversation recovery.</summary>
public sealed record AccountUsageReading(AccountUsageReadStatus Status, DateTimeOffset? ObservedAt = null,
    string? AccountLabel = null, IReadOnlyList<AccountUsageWindow>? Windows = null);

public sealed partial class ProviderSetup
{
    private static readonly TimeSpan AccountUsageDeadline = TimeSpan.FromSeconds(12);

    public static bool SupportsAccountUsage(ProviderInstanceInfo instance) =>
        instance.Driver == ProviderDriverKind.Codex && (instance.Configuration is null ||
            instance.Configuration is { RemoteHost.Length: 0, LaunchArguments.Length: 0, ServerUrl.Length: 0,
                LoginMethod: "" or "browser" or "managed" });

    public Task<AccountUsageReading> ReadAccountUsageAsync(ProviderInstanceInfo instance, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!SupportsAccountUsage(instance)) return Task.FromResult(new AccountUsageReading(AccountUsageReadStatus.UnsupportedRoute));
        return CreateLaunch(instance, "", forTurn: false) is { } launch
            ? ReadCodexAccountUsageAsync(launch, token)
            : Task.FromResult(new AccountUsageReading(AccountUsageReadStatus.ExecutableUnavailable));
    }

    /// <summary>Non-mutating credential evidence for an already confirmed native quota failure.</summary>
    public static string? UsageRecoveryCredentialProof(ProviderInstanceInfo instance, ProviderLaunch launch)
    {
        if (launch.Remote is not null) return null;
        if (instance.Driver == ProviderDriverKind.Cursor && instance.Configuration?.LoginMethod == "sdk" &&
            launch.Environment.GetValueOrDefault("LIBERCODE_CURSOR_KEY") is { Length: > 0 } cursorKey)
            return Hash("cursor-sdk-key-v1", cursorKey);
        if (!SupportsAccountUsage(instance) || launch.Arguments.Count != 0) return null;
        try
        {
            var start = StartInfo(launch, ["app-server"], rpc: true, workingDirectory: UserHome);
            CodexProcessSession.ApplyLocalEnvironment(start);
            if (HasCustomAccountRouting(start)) return null;
            start.Environment.TryGetValue("CODEX_HOME", out var root);
            if (string.IsNullOrEmpty(root)) root = Path.Combine(UserHome, ".codex");
            if (ReadCodexAccountBinding(root) is not { } binding ||
                CodexManagedAuthEpoch(root) is null || CodexManagedAuthEpoch(binding.PhysicalHome) is null)
                return null;
            return Hash("codex-file-auth-v1:" + binding.PhysicalHome, binding.Digest);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }

        static string Hash(string scope, string material) =>
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(scope + "\0" + material)));
    }

    private static bool HasCustomAccountRouting(ProcessStartInfo start) =>
        start.Environment.Any(pair => !string.IsNullOrEmpty(pair.Value) &&
            pair.Key is "OPENAI_API_KEY" or "CODEX_API_KEY" or "OPENAI_BASE_URL" or "CODEX_OPENAI_BASE_URL");

    internal static async Task<AccountUsageReading> ReadCodexAccountUsageAsync(ProviderLaunch launch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (launch.Remote is not null || launch.Arguments.Count != 0)
            return new(AccountUsageReadStatus.UnsupportedRoute);
        try
        {
            var offline = PrepareProbeLaunch(launch, offlineExecutableResolution: true)!;
            var start = StartInfo(offline, ["app-server"], rpc: true, workingDirectory: UserHome);
            CodexProcessSession.ApplyLocalEnvironment(start);
            start.Environment.TryGetValue("CODEX_HOME", out var root);
            if (string.IsNullOrEmpty(root)) root = Path.Combine(UserHome, ".codex");
            if (ProviderContinuationScope.PhysicalLocalWorkspace(root) is not { } physicalRoot)
                return new(AccountUsageReadStatus.IdentityUnavailable);

            // Use the exact same home for both native reads and the binding.
            // Do not run from an arbitrary project or read model/transcript data.
            start.Environment["CODEX_HOME"] = physicalRoot;
            if (HasCustomAccountRouting(start))
                return new(AccountUsageReadStatus.UnsupportedRoute);
            var original = ReadCodexAccountBinding(root);
            var authEpoch = CodexManagedAuthEpoch(root);
            var canonicalEpoch = CodexManagedAuthEpoch(physicalRoot);
            if (original is null || authEpoch is null || canonicalEpoch is null)
                return new(AccountUsageReadStatus.IdentityUnavailable);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(AccountUsageDeadline);
            var ct = timeout.Token;
            using var rpc = new RpcProcess(start, isCodexAppServer: true, local: true, ct,
                environmentPrepared: true, discardError: true);
            if (!await InitializeCodexAsync(rpc, ct).ConfigureAwait(false))
                return new(AccountUsageReadStatus.ReadFailed);

            var changed = false;
            void Observe(JsonElement frame)
            {
                // Sparse quota notifications are deliberately not merged. This
                // read represents one complete request under one credential.
                if (Text(frame, "method") is "account/updated" or "account/login/completed" or "account/logout/completed")
                    changed = true;
            }

            const string accountRead = "\"method\":\"account/read\",\"params\":{\"refreshToken\":false}";
            var first = AccountIdentity(await rpc.RequestAsync(accountRead, false, ct, Observe).ConfigureAwait(false));
            if (first is null) return new(AccountUsageReadStatus.IdentityUnavailable);
            var quota = await rpc.RequestAsync("\"method\":\"account/rateLimits/read\",\"params\":null",
                false, ct, Observe).ConfigureAwait(false);
            var last = AccountIdentity(await rpc.RequestAsync(accountRead, false, ct, Observe).ConfigureAwait(false));
            ct.ThrowIfCancellationRequested();
            if (changed || first != last || CodexManagedAuthEpoch(root) != authEpoch ||
                CodexManagedAuthEpoch(physicalRoot) != canonicalEpoch || original != ReadCodexAccountBinding(root))
                return new(AccountUsageReadStatus.IdentityChanged);

            var now = DateTimeOffset.UtcNow;
            var windows = ReadAccountUsageWindows(Field(quota, "result"), now);
            if (windows is null)
                return new(AccountUsageReadStatus.SnapshotUnavailable);
            return new(AccountUsageReadStatus.Ready, now, MaskAccount(first.Value.Email), windows);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(AccountUsageReadStatus.ReadFailed);
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or
            JsonException or ArgumentException or UnauthorizedAccessException)
        {
            token.ThrowIfCancellationRequested();
            return new(AccountUsageReadStatus.ReadFailed);
        }
    }

    private static (string Email, string Plan)? AccountIdentity(JsonElement response)
    {
        var account = Field(Field(response, "result"), "account");
        var email = Text(account, "email");
        if (Text(account, "type") != "chatgpt" || email is not { Length: > 2 and <= 254 } ||
            email.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)) ||
            email.IndexOf('@') <= 0 || email.LastIndexOf('@') != email.IndexOf('@') || email.EndsWith('@'))
            return null;
        return (email, Text(account, "planType"));
    }

    private static string MaskAccount(string email) => "•••" + email[email.IndexOf('@')..];

    private sealed record AccountBinding(string PhysicalHome, string Digest);

    private static AccountBinding? ReadCodexAccountBinding(string root)
    {
        if (ProviderContinuationScope.PhysicalLocalWorkspace(root) is not { } home ||
            !IsUnambiguousFileAuth(home)) return null;
        const int limit = 65_536;
        byte[]? bytes = null;
        try
        {
            var file = new FileInfo(Path.Combine(home, "auth.json"));
            if (!file.Exists || file.LinkTarget is not null || file.Length is <= 0 or > limit) return null;
            bytes = new byte[checked((int)file.Length + 1)];
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var count = stream.ReadAtLeast(bytes.AsSpan(), bytes.Length, throwOnEndOfStream: false);
            if (count <= 0 || count == bytes.Length) return null;
            using var auth = JsonDocument.Parse(bytes.AsMemory(0, count), new JsonDocumentOptions { MaxDepth = 24 });
            var doc = auth.RootElement;
            if (Text(doc, "auth_mode") != "chatgpt" || Text(doc, "OPENAI_API_KEY").Length != 0 ||
                Field(Field(doc, "tokens"), "account_id") is not { ValueKind: JsonValueKind.String } accountId ||
                accountId.ValueEquals(""))
                return null;
            // The complete file generational binding covers the workspace and
            // tokens, not merely display email or filesystem mtime. Never
            // persist either the digest or raw credential in the usage panel.
            return new(home, Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0, count))));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
        finally { if (bytes is not null) CryptographicOperations.ZeroMemory(bytes); }
    }

    private static bool IsUnambiguousFileAuth(string home)
    {
        // File is Codex's default. A file left behind by a keyring/auto
        // profile does not prove which account the running CLI selected.
        // Accept only simple explicit file declarations; fail closed on
        // configuration constructs that can change the credential source.
        foreach (var name in new[] { "config.toml", "requirements.toml" })
        {
            var path = Path.Combine(home, name);
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists) continue;
                if (file.LinkTarget is not null || file.Length > 65_536) return false;
                var buffer = new char[checked((int)file.Length + 1)];
                using var reader = new StreamReader(path);
                var size = reader.ReadBlock(buffer, 0, buffer.Length);
                if (size == buffer.Length) return false;
                foreach (var line in new string(buffer, 0, size).Split('\n'))
                {
                    var text = line.Trim();
                    if (text.StartsWith('#')) continue;
                    if (text.Contains("forced_chatgpt_workspace_id", StringComparison.Ordinal) ||
                        text.Contains("chatgpt_base_url", StringComparison.Ordinal)) return false;
                    if (!text.Contains("cli_auth_credentials_store", StringComparison.Ordinal)) continue;
                    var equals = text.IndexOf('=');
                    if (equals < 0 || text[..equals].Trim() != "cli_auth_credentials_store" ||
                        text[(equals + 1)..].Split('#', 2)[0].Trim() is not ("\"file\"" or "'file'"))
                        return false;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false;
            }
        }
        return true;
    }

    internal static IReadOnlyList<AccountUsageWindow>? ReadAccountUsageWindows(JsonElement response, DateTimeOffset observedAt)
    {
        var groups = Field(response, "rateLimitsByLimitId");
        var snapshot = groups.ValueKind == JsonValueKind.Object ? Field(groups, "codex") : Field(response, "rateLimits");
        if (snapshot.ValueKind != JsonValueKind.Object ||
            Field(snapshot, "limitId") is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } &&
                Text(snapshot, "limitId") != "codex")
            return null;

        return
        [
            Read("primary", AccountUsageWindowKind.Primary, "usedPercent"),
            Read("secondary", AccountUsageWindowKind.Secondary, "usedPercent"),
            Read("individualLimit", AccountUsageWindowKind.Individual, "remainingPercent")
        ];

        AccountUsageWindow Read(string field, AccountUsageWindowKind kind, string percentField)
        {
            var window = Field(snapshot, field);
            var raw = Field(window, percentField);
            decimal? percent = raw.ValueKind == JsonValueKind.Number && raw.TryGetDecimal(out var used) &&
                used is >= 0 and <= 100 ? used : null;
            var rawDuration = Field(window, "windowDurationMins");
            int? duration = rawDuration.ValueKind == JsonValueKind.Number &&
                rawDuration.TryGetInt32(out var minutes) && minutes is > 0 and <= 44_640 ? minutes : null;

            DateTimeOffset? reset = null;
            var rawTime = Field(window, "resetsAt");
            if (rawTime.ValueKind == JsonValueKind.Number && rawTime.TryGetInt64(out var seconds) &&
                seconds > observedAt.ToUnixTimeSeconds() &&
                seconds - observedAt.ToUnixTimeSeconds() <= 31L * 24 * 60 * 60 &&
                seconds <= 253402300799)
                reset = DateTimeOffset.FromUnixTimeSeconds(seconds);
            return new(kind, percent, duration, reset);
        }
    }
}
