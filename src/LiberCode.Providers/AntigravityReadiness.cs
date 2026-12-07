using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private readonly object _antigravityInventoryGate = new();
    private readonly Dictionary<string, AntigravityInventoryState> _antigravityInventory = new();
    private long _antigravityProbeSequence;
    private static readonly TimeSpan AntigravityInventoryLifetime = TimeSpan.FromMinutes(10);

    private sealed record AntigravityInventoryScope(ProviderConfiguration Configuration, string Executable,
        long ExecutableWriteTime, long ExecutableLength, string CredentialHash);
    private sealed record AntigravityInventoryEntry(AntigravityInventoryScope Scope, DateTimeOffset Observed,
        IReadOnlyList<ModelDescriptor> Models);

    private sealed record AntigravityInventoryState(long Probe, AntigravityInventoryEntry? Entry);

    private static string AntigravityCredentialHash(string secret) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    private static AntigravityInventoryScope? ReadAntigravityInventoryScope(ProviderConfiguration configuration,
        string executable, string secret)
    {
        // The ACP session does not report a stable Google identity. Never retain a previous
        // OAuth/ADC account's models or guess whose credentials an SSH device is using.
        if (configuration.RemoteHost.Length > 0 || executable.Length == 0 || secret.Length == 0 ||
            configuration.LoginMethod is not ("gemini-api-key" or "agent-platform")) return null;
        try
        {
            var file = new FileInfo(executable);
            if (!file.Exists) return null;
            return new(configuration, file.FullName, file.LastWriteTimeUtc.Ticks, file.Length,
                AntigravityCredentialHash(secret));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private long BeginAntigravityInventoryProbe(string id, ProviderConfiguration configuration, string secret)
    {
        var hash = AntigravityCredentialHash(secret);
        lock (_antigravityInventoryGate)
        {
            var entry = _antigravityInventory.GetValueOrDefault(id)?.Entry;
            if (entry is not null && (entry.Scope.Configuration != configuration || entry.Scope.CredentialHash != hash))
                entry = null;
            var probe = ++_antigravityProbeSequence;
            _antigravityInventory[id] = new(probe, entry);
            return probe;
        }
    }

    private void CompleteAntigravityInventoryProbe(ProviderInstanceInfo instance, long probe, string executable, string secret,
        ProviderHealth health, IReadOnlyList<ModelDescriptor>? inventory)
    {
        var scope = ReadAntigravityInventoryScope(instance.Configuration ?? new(), executable, secret);
        lock (_antigravityInventoryGate)
        {
            if (!_antigravityInventory.TryGetValue(instance.InstanceId, out var state) || state.Probe != probe) return;
            if (scope is null || health is ProviderHealth.SignedOut or ProviderHealth.Missing or ProviderHealth.Misconfigured or
                ProviderHealth.RemoteUnavailable or ProviderHealth.AcpProtocolIncompatible or ProviderHealth.AntigravityRuntimeIncompatible)
                _antigravityInventory.Remove(instance.InstanceId);
            else if (health == ProviderHealth.Ready && inventory is not null)
                _antigravityInventory[instance.InstanceId] = new(probe, new(scope, DateTimeOffset.UtcNow,
                    Array.AsReadOnly(inventory.ToArray())));
        }
    }

    public void InvalidateAntigravityInventory(string instanceId)
    {
        lock (_antigravityInventoryGate)
            _antigravityInventory.Remove(instanceId);
        _antigravityPathChecks.TryRemove(instanceId, out _);
    }

    private IReadOnlyList<ModelDescriptor>? ReadVerifiedAntigravityInventory(ProviderInstanceInfo instance,
        string executable, string secret)
    {
        var scope = ReadAntigravityInventoryScope(instance.Configuration ?? new(), executable, secret);
        lock (_antigravityInventoryGate)
        {
            if (_antigravityInventory.GetValueOrDefault(instance.InstanceId) is not { Entry: { } entry } state)
                return null;
            if (DateTimeOffset.UtcNow - entry.Observed <= AntigravityInventoryLifetime && scope == entry.Scope)
                return entry.Models;
            _antigravityInventory[instance.InstanceId] = state with { Entry = null };
            return null;
        }
    }

    public ProviderDetection InspectCachedAntigravityReadiness(ProviderInstanceInfo instance, string secret, CancellationToken ct)
    {
        var cold = InspectLocalAntigravityReadiness(instance, secret, ct);
        var models = ReadVerifiedAntigravityInventory(instance, cold.Executable, secret);
        return models is null ? cold : cold with { Instance = cold.Instance with { Models = models } };
    }

    internal static bool ReportsAntigravityInventory(JsonElement session)
    {
        var native = Field(Field(session, "models"), "availableModels");
        if (native.ValueKind == JsonValueKind.Array &&
            native.EnumerateArray().All(item => Text(item, "modelId").Length > 0)) return true;

        var choices = Field(AcpClientDriver.FindSessionConfig(session, "model"), "options");
        return choices.ValueKind == JsonValueKind.Array &&
            choices.EnumerateArray().All(item => Field(item, "options") is { ValueKind: JsonValueKind.Array } group
                ? group.EnumerateArray().All(option => Text(option, "value").Length > 0)
                : Text(item, "value").Length > 0);
    }

    /// <summary>Check installation/configuration without spawning agy or staging its profile.</summary>
    public static ProviderDetection InspectLocalAntigravityReadiness(ProviderInstanceInfo instance, string secret, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (instance.Driver != ProviderDriverKind.Antigravity)
            throw new ArgumentException("Expected an Antigravity provider.", nameof(instance));

        var config = instance.Configuration ?? new();
        if (config.RemoteHost.Length > 0) return Result(ProviderHealth.Unverified);
        try
        {
            if (Validate(instance.Driver, config, secret) is not null) return Result(ProviderHealth.Misconfigured);
            var executable = FindExecutable(instance.Driver, config.BinaryPath);
            return executable is null ? Result(ProviderHealth.Missing) : Result(ProviderHealth.Unverified, executable);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Result(ProviderHealth.Unverified);
        }

        ProviderDetection Result(ProviderHealth health, string executable = "") => new(instance with
        {
            IsAvailable = executable.Length > 0,
            IsAuthenticated = false,
            Models = [],
            ModelUpdateRequirements = null,
            ModelUpdateChannel = null,
            NewModelIds = null,
        }, health, executable);
    }
}
