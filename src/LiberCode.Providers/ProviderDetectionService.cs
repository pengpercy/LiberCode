using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    public Action<string>? OnProviderProbeDiagnostic { get; init; }

    private static readonly HttpClient OpenCodeClient = new(new HttpClientHandler { AllowAutoRedirect = false });

    public async Task<ProviderDetection> DetectAsync(ProviderInstanceInfo instance, string secret, CancellationToken cancellationToken = default,
        bool checkModelUpdateChannel = false, bool offlineExecutableResolution = false, ProviderDevice? registeredAcpDevice = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var config = instance.Configuration ?? new();
        var antigravityProbe = instance.Driver == ProviderDriverKind.Antigravity
            ? BeginAntigravityInventoryProbe(instance.InstanceId, config, secret) : 0;
        ProviderLaunch? launch = null;
        IReadOnlyList<ProviderAuthMethod>? authMethods = null;
        Version? modelVersion = null;
        var localClaudeGateway = false;
        ProviderModelUpdateChannel? updateChannel = null;
        var live = instance.Driver is ProviderDriverKind.Codex or ProviderDriverKind.Claude
            ? _modelManifest.Current.Catalog(instance.Driver) : null;
        PiProbeResult? pi = null;
        MuseProbeResult? muse = null;
        KiroProbeResult? kiro = null;
        AcpRegistryProbeResult? registry = null;
        var registryV1 = instance.Driver == ProviderDriverKind.AcpRegistry && !config.AcpV2Preview;
        OpenCodeProbeResult? openCode = null;
        FxProbeResult? fx = null;
        string? antigravityDetail = null, antigravityVersion = null, claudeDetail = null;
        IReadOnlyList<string>? antigravityDetailValues = null, claudeDetailValues = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(instance.Driver switch
        {
            ProviderDriverKind.Antigravity => 90,
            ProviderDriverKind.Pi => 55,
            ProviderDriverKind.Claude => 47,
            ProviderDriverKind.Fx or ProviderDriverKind.Kiro => 45,
            ProviderDriverKind.Muse => 26,
            ProviderDriverKind.Cursor when config.LoginMethod == "sdk" => 70,
            _ when registryV1 => 60,
            _ => 18
        }));
        var ct = timeout.Token;
        try
        {
            if (Validate(instance.Driver, config, secret) is { } validation)
            {
                if (instance.Driver == ProviderDriverKind.Pi)
                    pi = new(ProviderHealth.Misconfigured, [], null, validation);
                else if (antigravityProbe != 0) antigravityDetail = validation;
                return Result(ProviderHealth.Misconfigured);
            }
            if (instance.Driver == ProviderDriverKind.OpenCode && TryServerUri(config.ServerUrl, out var server))
            {
                using var client = CreateOpenCodeServerClient(config, server!);
                openCode = await ReadOpenCodeServerProbeAsync(server!, secret, ct, client);
                return Result(openCode.Health, openCode.Models);
            }
            if (instance.Driver == ProviderDriverKind.Cursor && config.LoginMethod == "sdk")
            {
                launch = CursorSdkLaunch("check", config);
                launch = PrepareProbeLaunch(launch, offlineExecutableResolution);
                if (launch is null) return Result(ProviderHealth.Missing);
                try { await VerifyCursorSdkRuntimeAsync(launch with { Arguments = [] }, ct); }
                catch (CursorSdkRuntimeException failure)
                {
                    return Result(failure.Problem == CursorSdkRuntimeProblem.BelowMinimum
                        ? ProviderHealth.RuntimeIncompatible : ProviderHealth.Unverified);
                }
                var (key, browser) = CursorSdkCredentialSource(OwnedCredentialId(instance), secret);
                var cursor = await ReadCursorSdkProbeAsync(key, browser, config, ct);
                return ApplyCursorSdkProbeDiagnostic(Result(cursor.Health, cursor.Models), cursor);
            }
            if (antigravityProbe != 0 && config.RemoteHost.Length == 0 &&
                FindExecutable(instance.Driver, config.BinaryPath) is { } antigravityExecutable &&
                !LooksLikeAntigravityCli(antigravityExecutable))
                return Result(ProviderHealth.Missing);
            launch = CreateLaunch(instance, secret, forTurn: false);
            launch = PrepareProbeLaunch(launch, offlineExecutableResolution);
            if (launch is null)
                return Result(config.RemoteHost.Length > 0 ? ProviderHealth.RemoteUnavailable : ProviderHealth.Missing);
            if (launch.Remote is not null)
            {
                var (resolved, remoteHealth) = instance.Driver == ProviderDriverKind.AcpRegistry && config.AcpV2Preview
                    ? await ResolveRegisteredRemoteAcpAsync(launch, registeredAcpDevice, projectDirectory: null, ct)
                    : await ResolveRemoteProviderAsync(launch, ct);
                launch = resolved;
                if (launch is null) return Result(remoteHealth);
            }
            if (instance.Driver == ProviderDriverKind.AcpRegistry && config.AcpV2Preview)
            {
                var preview = await DetectAcpPreviewAsync(launch, ct);
                return Result(preview.Health, preview.Models);
            }
            if (registryV1)
            {
                registry = await DetectAcpRegistryV1Async(launch, config.LoginMethod, ct);
                cancellationToken.ThrowIfCancellationRequested();
                authMethods = registry.Methods;
                return Result(registry.Health, registry.Models);
            }
            if (instance.Driver == ProviderDriverKind.Antigravity)
            {
                string? catalogDirectory = null;
                if (antigravityProbe != 0 && launch.Remote is null)
                {
                    catalogDirectory = Path.Combine(dataDirectory, "provider-probe", "antigravity");
                    Directory.CreateDirectory(catalogDirectory);
                }
                var acp = await DetectAcpAsync(instance.Driver, launch, ct, catalogDirectory);
                authMethods = acp.Methods;
                if (antigravityProbe != 0)
                {
                    antigravityVersion = acp.Version;
                    antigravityDetail = acp.Detail;
                    if (acp.Health == ProviderHealth.AntigravityRuntimeIncompatible)
                        antigravityDetailValues = [acp.Version!, launch.Executable];
                }
                return Result(acp.Health, acp.Models);
            }
            if (instance.Driver == ProviderDriverKind.Fx)
            {
                fx = await DetectFxAsync(launch, ct);
                return Result(fx.Health, fx.Models);
            }
            if (instance.Driver == ProviderDriverKind.Pi)
            {
                pi = await DetectPiAsync(launch, ParseArguments(config.LaunchArguments), ct);
                cancellationToken.ThrowIfCancellationRequested();
                return Result(pi.Health, pi.Models);
            }
            if (instance.Driver == ProviderDriverKind.Muse)
            {
                muse = await DetectMuseAsync(launch, ct);
                cancellationToken.ThrowIfCancellationRequested();
                return Result(muse.Health, muse.Models);
            }
            if (instance.Driver == ProviderDriverKind.Kiro)
            {
                kiro = await DetectKiroAsync(launch, ct);
                cancellationToken.ThrowIfCancellationRequested();
                return Result(kiro.Health, kiro.Models);
            }
            if (instance.Driver == ProviderDriverKind.Claude)
            {
                localClaudeGateway = IsLocalClaudeGateway(launch);
                var claude = await DetectClaudeAsync(launch, localClaudeGateway, ct);
                (modelVersion, claudeDetail, claudeDetailValues) = (claude.Version, claude.Detail, claude.DetailValues);
                if (checkModelUpdateChannel && !localClaudeGateway && modelVersion is not null &&
                    GetProviderModelUpdateRequirements(instance.Driver, modelVersion, claude.Models, live).Count > 0)
                    updateChannel = await ReadModelUpdateChannelAsync(instance.Driver, launch, ct);
                return Result(claude.Health, claude.Models);
            }
            if (instance.Driver == ProviderDriverKind.Codex)
                modelVersion = await ReadCliModelCompatibilityVersionAsync(instance.Driver, launch, ct);
            if (instance.Driver == ProviderDriverKind.OpenCode)
            {
                openCode = await DetectLocalOpenCodeAsync(launch, ct, cancellationToken);
                return Result(openCode.Health, openCode.Models) with { Version = openCode.Version };
            }
            var (health, inventory) = instance.Driver switch
            {
                ProviderDriverKind.Codex => await DetectCodexAsync(
                    CodexAppServerStartup.ForStartupProbe(launch, ParseArguments(config.LaunchArguments)), ct, cancellationToken),
                _ => await DetectCliAsync(instance.Driver, launch, ct)
            };
            if (checkModelUpdateChannel && !localClaudeGateway && modelVersion is not null &&
                GetProviderModelUpdateRequirements(instance.Driver, modelVersion, inventory, live).Count > 0)
                updateChannel = await ReadModelUpdateChannelAsync(instance.Driver, launch, ct);
            return Result(health, inventory);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (antigravityProbe != 0) antigravityDetail = AntigravityRefreshTimeout;
            if (registryV1) registry = new(ProviderHealth.Unverified, [], [], Detail: AcpRegistryTestSessionTimedOut);
            if (timeout.IsCancellationRequested) ProviderProbeDiagnostics.Report(OnProviderProbeDiagnostic, ProviderProbeDiagnostics.Timeout);
            return Result(ProviderHealth.Unverified);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or JsonException or HttpRequestException
                                   or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (ex is ProviderStartupOutputLimitException)
                ProviderProbeDiagnostics.Report(OnProviderProbeDiagnostic, ProviderProbeDiagnostics.OutputLimit);
            return Result(ProviderHealth.Unverified);
        }

        ProviderDetection Result(ProviderHealth status, IReadOnlyList<ModelDescriptor>? inventory = null)
        {
            if (status == ProviderHealth.Missing && config.RemoteHost.Length == 0)
                ProviderProbeDiagnostics.Report(OnProviderProbeDiagnostic, ProviderProbeDiagnostics.ExecutableMissing);
            var available = status != ProviderHealth.AcpProtocolIncompatible &&
                (status is ProviderHealth.Ready or ProviderHealth.ReadyWithUnknownLogin or ProviderHealth.SignedOut
                or ProviderHealth.ModelCatalogUnavailable or ProviderHealth.InstalledWithUncheckedLogin || launch is not null);
            if (antigravityProbe != 0 && !cancellationToken.IsCancellationRequested)
                CompleteAntigravityInventoryProbe(instance, antigravityProbe, launch?.Executable ?? "", secret, status, inventory);
            var hasClaudeFallback = instance.Driver == ProviderDriverKind.Claude && !localClaudeGateway &&
                status == ProviderHealth.Unverified && inventory is { Count: > 0 };
            var models = (status is ProviderHealth.Ready or ProviderHealth.ReadyWithUnknownLogin || hasClaudeFallback)
                ? (localClaudeGateway ? inventory ?? [] : ApplyProviderModelManifest(instance, modelVersion, inventory ?? [], live))
                    .Concat(instance.Driver == ProviderDriverKind.Muse
                        ? ConfiguredModels(instance).Select(model => WithMuseEffort(model, default))
                        : ConfiguredModels(instance)).DistinctBy(model => model.Id).ToArray() :
                instance.Driver == ProviderDriverKind.Antigravity &&
                status is ProviderHealth.Unverified or ProviderHealth.ModelCatalogUnavailable
                    ? ReadVerifiedAntigravityInventory(instance, launch?.Executable ?? "", secret) ?? []
                    : [];
            IReadOnlyList<ProviderModelUpdateRequirement> requirements = localClaudeGateway ? [] :
                GetProviderModelUpdateRequirements(instance.Driver, modelVersion, inventory ?? [], live);
            var newModelIds = NewProviderModelIds(instance.Driver, models, live, DateTimeOffset.UtcNow);
            var updated = instance with
            {
                IsAvailable = available, IsAuthenticated = status == ProviderHealth.Ready, Models = models,
                ModelUpdateRequirements = requirements.Count > 0 ? requirements : null,
                ModelUpdateChannel = updateChannel, NewModelIds = newModelIds.Count > 0 ? newModelIds : null
            };
            if (antigravityProbe != 0)
            {
                antigravityDetail ??= status switch
                {
                    ProviderHealth.Missing => config.BinaryPath.Trim().Length == 0 ? AntigravityMissing : AntigravityCustomMissing,
                    ProviderHealth.SignedOut => AntigravityRefreshSignIn,
                    ProviderHealth.AntigravityRuntimeIncompatible => AntigravityOldVersion,
                    ProviderHealth.Unverified or ProviderHealth.ModelCatalogUnavailable => AntigravityRefreshFailure,
                    _ => null
                };
            }
            return new(updated, status, launch?.Executable ?? "", authMethods)
            {
                Detail = antigravityDetail ?? fx?.Detail ?? muse?.Detail ?? kiro?.Detail ?? openCode?.Detail ?? pi?.Detail ?? registry?.Detail ?? claudeDetail ?? ((instance.Driver, status) switch
                {
                    (ProviderDriverKind.Pi, ProviderHealth.Missing) => PiMissingDetail,
                    (ProviderDriverKind.Muse, ProviderHealth.Missing) => MuseMissingDetail,
                    (ProviderDriverKind.Kiro, ProviderHealth.Missing) => KiroMissingDetail,
                    (ProviderDriverKind.OpenCode, ProviderHealth.Missing) => OpenCodeCliMissing,
                    (ProviderDriverKind.Fx, ProviderHealth.Missing) => FxMissing,
                    (ProviderDriverKind.Claude, ProviderHealth.Missing) => "在 PATH 中找不到 Claude Agent CLI（`claude`）。",
                    (ProviderDriverKind.AcpRegistry, ProviderHealth.Missing) when registryV1 && config.RegistryVersion.Length == 0 => AcpRegistryLocalMissing,
                    (ProviderDriverKind.AcpRegistry, ProviderHealth.Unverified) when registryV1 => AcpRegistryTestSessionFailed,
                    _ => null
                }),
                DetailValues = antigravityDetailValues ?? fx?.DetailValues ?? pi?.DetailValues ?? registry?.DetailValues ?? claudeDetailValues,
                Version = antigravityVersion ?? muse?.Version ?? kiro?.Version ?? fx?.Version ?? pi?.Version ?? (instance.Driver == ProviderDriverKind.Claude ||
                    instance.Driver == ProviderDriverKind.Codex && string.IsNullOrEmpty(config.RemoteHost) && launch?.Remote is null
                    ? modelVersion?.ToString() : null) ??
                    (registry is null ? null : config.RegistryVersion.Length > 0 ? config.RegistryVersion : registry.Version)
            };
        }
    }

    internal static ProviderLaunch? PrepareProbeLaunch(ProviderLaunch? launch, bool offlineExecutableResolution)
    {
        if (!offlineExecutableResolution || launch is null || launch.Remote is not null) return launch;
        // An inventory refresh must not trigger mise installation or rewrite a shared local tool.
        var environment = new Dictionary<string, string>(launch.Environment) { ["MISE_OFFLINE"] = "1" };
        return launch with { Environment = environment };
    }

    private static async Task<(ProviderHealth, IReadOnlyList<ModelDescriptor>)> DetectCodexAsync(
        ProviderLaunch launch, CancellationToken ct, CancellationToken callerCancellation)
    {
        using var rpc = new RpcProcess(launch, ["app-server"], ct);
        if (!await InitializeCodexAsync(rpc, ct)) return (ProviderHealth.Unverified, []);
        var account = Field(await rpc.RequestAsync("\"method\":\"account/read\",\"params\":{}", false, ct), "result");
        var catalog = await ReadCodexCatalogAsync(account, (cursor, token) =>
        {
            var args = cursor.Length == 0 ? "{\"limit\":100}" : "{\"limit\":100,\"cursor\":" + Quote(cursor) + "}";
            return rpc.RequestAsync("\"method\":\"model/list\",\"params\":" + args, false, token);
        }, ct);
        if (catalog.Health is ProviderHealth.Ready or ProviderHealth.ReadyWithUnknownLogin or ProviderHealth.SignedOut)
            await rpc.CompleteSuccessfulLocalCodexProbeAsync(ct);
        callerCancellation.ThrowIfCancellationRequested();
        return catalog;
    }

    internal static async Task<(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models)> ReadCodexCatalogAsync(
        JsonElement account, Func<string, CancellationToken, Task<JsonElement>> fetchPage, CancellationToken ct)
    {
        var identity = Field(account, "account");
        var requiresOpenAi = Field(account, "requiresOpenaiAuth");
        var health = identity.ValueKind switch
        {
            JsonValueKind.Object => ProviderHealth.Ready,
            JsonValueKind.Null or JsonValueKind.Undefined when requiresOpenAi.ValueKind == JsonValueKind.True => ProviderHealth.SignedOut,
            JsonValueKind.Null or JsonValueKind.Undefined when requiresOpenAi.ValueKind == JsonValueKind.False => ProviderHealth.ReadyWithUnknownLogin,
            _ => ProviderHealth.Unverified
        };
        // model/list may succeed for custom routes without proving an OpenAI login.
        if (health is ProviderHealth.SignedOut or ProviderHealth.Unverified)
            return (health, []);

        var inventory = new List<ModelDescriptor>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string cursor = "";
        for (var page = 0; page < 10; page++)
        {
            var response = await fetchPage(cursor, ct);
            var result = Field(response, "result");
            var data = Field(result, "data");
            var nextCursor = Field(result, "nextCursor");
            if (Field(response, "error").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) ||
                data.ValueKind != JsonValueKind.Array ||
                nextCursor.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.String))
                break;

            foreach (var item in data.EnumerateArray())
            {
                if (string.IsNullOrWhiteSpace(Text(item, "model", "id")))
                    return (ProviderHealth.ModelCatalogUnavailable, []);
                if (ReadCodexCatalogModel(item) is { } model)
                    inventory.Add(model);
            }

            var next = Text(result, "nextCursor");
            if (next.Length == 0)
                return (health, inventory);
            if (string.IsNullOrWhiteSpace(next) || !seen.Add(next)) break;
            cursor = next;
        }
        // An authenticated account is not evidence that model/list succeeded.
        // Never replace the last good catalog with an incomplete page sequence.
        return (ProviderHealth.ModelCatalogUnavailable, []);
    }

    internal static ModelDescriptor? ReadCodexCatalogModel(JsonElement item)
    {
        var id = Text(item, "model", "id");
        if (id.Length == 0 || Field(item, "hidden").ValueKind == JsonValueKind.True) return null;
        var effortOptions = Field(item, "supportedReasoningEfforts") is { ValueKind: JsonValueKind.Array } reportedEfforts
            ? reportedEfforts.EnumerateArray().Select(value => new ModelEffortOption(
                Text(value, "reasoningEffort"), "", Text(value, "description")))
                .Where(value => value.Id.Length > 0).DistinctBy(value => value.Id).ToArray() : [];
        var tiers = ReadCodexServiceTiers(item);
        // Match the pinned T3 Codex capability projection: a claimed default
        // is not itself a supported option, including the Astra family override.
        var defaultEffort = ModelFamily(ProviderDriverKind.Codex, id) == "gpt-6-astra"
            ? "medium" : Text(item, "defaultReasoningEffort");
        var defaultTier = Text(item, "defaultServiceTier");
        return Model(ProviderDriverKind.Codex, id, Text(item, "displayName")) with
        {
            EffortLevels = effortOptions.Select(option => option.Id).ToArray(), EffortOptions = effortOptions,
            DefaultEffort = effortOptions.Any(option => option.Id == defaultEffort) ? defaultEffort : "",
            SupportsFastMode = tiers.Any(tier => tier.Id is "fast" or "priority"), ServiceTiers = tiers,
            DefaultServiceTier = tiers.Any(tier => tier.Id == defaultTier) ? defaultTier : null,
            IsLegacy = Text(item, "upgrade").Length > 0,
            SupportsImageInput = ReadCodexImageInput(Field(item, "inputModalities"))
        };
    }

    private static bool? ReadCodexImageInput(JsonElement modalities)
    {
        // The Codex model/list field is optional, while a valid empty array
        // explicitly advertises no modalities. Do not manufacture a positive
        // capability from a missing field or a malformed/unknown enum value.
        if (modalities.ValueKind != JsonValueKind.Array) return null;
        var supportsImage = false;
        foreach (var item in modalities.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) return null;
            var modality = item.GetString();
            if (modality is not ("text" or "image" or "audio")) return null;
            supportsImage |= modality == "image";
        }
        return supportsImage;
    }

    private static ModelServiceTier[] ReadCodexServiceTiers(JsonElement item)
    {
        var tiers = Field(item, "serviceTiers");
        var described = tiers.ValueKind == JsonValueKind.Array
            ? tiers.EnumerateArray().Select(tier => new ModelServiceTier(Text(tier, "id"), Text(tier, "name", "id"), Text(tier, "description")))
                .Where(tier => tier.Id.Length > 0).DistinctBy(tier => tier.Id).ToArray()
            : [];
        if (described.Length > 0) return described;
        return StringArray(Field(item, "additionalSpeedTiers"), value => value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "")
            .Distinct(StringComparer.Ordinal).Select(id => new ModelServiceTier(id, id switch
            {
                "fast" => "Fast", "ultrafast" => "Ultrafast", _ => id
            })).ToArray();
    }

    private static async Task<(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models)> DetectAcpPreviewAsync(
        ProviderLaunch launch, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || launch.Remote is not null)
            launch = launch with { Environment = new Dictionary<string, string>(launch.Environment) { ["BROWSER"] = "/usr/bin/false" } };
        using var rpc = new RpcProcess(launch, [], ct, discardError: true);
        var signedOut = false;
        var supportsPictures = false;
        var (contract, session) = await AcpClientDriver.StartPreviewSessionAsync(launch.Remote?.Directory ?? UserHome, async (body, token) =>
        {
            var message = await rpc.RequestAsync(body, false, token);
            var error = Field(message, "error");
            if (Field(error, "code") is { ValueKind: JsonValueKind.Number } code &&
                code.TryGetInt32(out var value) && value == -32000) signedOut = true;
            var result = error.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? Field(message, "result") : default;
            if (AcpClientDriver.ReadInitializeContract(result, 2) == AcpInitializeContract.V2)
                supportsPictures = launch.Remote is null && AcpClientDriver.SupportsPreviewPictures(result);
            return result;
        }, ct, allowV1Downgrade: false);
        if (contract is AcpInitializeContract.V1 or AcpInitializeContract.UnsupportedVersion)
            return (ProviderHealth.AcpProtocolIncompatible, []);
        if (signedOut) return (ProviderHealth.SignedOut, []);
        if (!AcpClientDriver.IsValidSessionSetup(session, AcpInitializeContract.V2))
            return (ProviderHealth.Unverified, []);
        return (ProviderHealth.ReadyWithUnknownLogin, ReadAcpPreviewModels(session, supportsPictures));
    }

    internal static IReadOnlyList<ModelDescriptor> ReadAcpPreviewModels(JsonElement session, bool supportsPictures)
    {
        var model = AcpClientDriver.ReadPreviewModelOption(session);
        var options = AcpClientDriver.EnumerateConfigChoices(model);
        var nativeModel = Text(model, "currentValue");
        var models = new List<ModelDescriptor> { Describe("default", "Default", active: true) };
        models.AddRange(options.Where(item => Text(item, "value") != "default").Select(item =>
            Describe(Text(item, "value"), Text(item, "name"), Text(item, "value") == nativeModel)));
        return models;

        // Discovery observes a single live model, not all agents' config permutations.
        // Never advertise that model's effort levels for a different named model.
        ModelDescriptor Describe(string id, string name, bool active)
        {
            var descriptor = new ModelDescriptor(id, name, ProviderDriverKind.AcpRegistry, [], "", SupportsImageInput: supportsPictures);
            return active ? WithAcpPreviewEffort(descriptor, session) : descriptor;
        }
    }

    private static ModelDescriptor WithAcpPreviewEffort(ModelDescriptor model, JsonElement session)
    {
        var effort = AcpClientDriver.ReadPreviewEffortOption(session);
        var efforts = AcpClientDriver.EnumerateConfigChoices(effort).Select(item =>
            new ModelEffortOption(Text(item, "value"), Text(item, "name"), Text(item, "description"))).ToArray();
        return model with { EffortLevels = efforts.Select(choice => choice.Id).ToArray(), EffortOptions = efforts,
            DefaultEffort = Text(effort, "currentValue") };
    }

    internal static async Task<ModelDescriptor?> ReadAcpPreviewModelOptionsAsync(ProviderLaunch launch, ModelDescriptor model,
        string directory, CancellationToken ct)
    {
        if (model.Driver != ProviderDriverKind.AcpRegistry ||
            launch.Remote is { } remote && (remote.AcpBinding is null || remote.Directory != directory)) return null;
        using var rpc = new RpcProcess(launch, [], ct, directory, discardError: true);
        var sequence = 0;
        async Task<JsonElement> Request(string body, CancellationToken ct)
        {
            var id = ++sequence;
            var response = await rpc.RequestAsync(body, false, ct);
            return response.IsResponse(id) && Text(response, "jsonrpc") == "2.0" &&
                (Field(response, "error").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
                ? Field(response, "result") : default;
        }

        var (contract, session) = await AcpClientDriver.StartPreviewSessionAsync(directory, Request, ct, allowV1Downgrade: false);
        if (contract != AcpInitializeContract.V2 || !AcpClientDriver.IsValidSessionSetup(session, AcpInitializeContract.V2))
            return null;

        // The picker's temporary session is empty: a named-model query may configure
        // it, but never resumes stored history, authenticates, grants tools or sends a prompt.
        if (model.Id != "default")
        {
            var option = AcpClientDriver.ReadPreviewModelOption(session);
            var configId = Text(option, "configId");
            if (configId.Length == 0 || !AcpClientDriver.EnumerateConfigChoices(option).Any(choice => Text(choice, "value") == model.Id))
                return null;
            if (Text(option, "currentValue") != model.Id)
            {
                var sessionId = Text(session, "sessionId");
                session = AcpClientDriver.ValidatePreviewConfigResult(await Request(
                    AcpClientDriver.BuildPreviewSelectBody(sessionId, configId, model.Id), ct), sessionId);
                var selected = AcpClientDriver.ReadPreviewModelOption(session);
                if (Text(selected, "configId") != configId || Text(selected, "currentValue") != model.Id)
                    return null;
            }
        }

        return Field(session, "configOptions").ValueKind == JsonValueKind.Array
            ? WithAcpPreviewEffort(model, session) : null;
    }

    private static async Task<(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models, IReadOnlyList<ProviderAuthMethod> Methods, string? Version, string? Detail)> DetectAcpAsync(ProviderDriverKind driver, ProviderLaunch launch, CancellationToken ct, string? catalogDirectory)
    {
        // Suppress opportunistic browser opening during background health checks.
        if (!OperatingSystem.IsWindows())
            launch = launch with { Environment = new Dictionary<string, string>(launch.Environment) { ["BROWSER"] = "/usr/bin/false" } };
        using var rpc = new RpcProcess(launch, [], ct, catalogDirectory, discardError: driver == ProviderDriverKind.Antigravity);
        var initialized = await InitializeAcpAsync(rpc, ct);
        var version = driver == ProviderDriverKind.Antigravity ? Text(Field(initialized, "agentInfo"), "version") : null;
        if (version?.Length == 0 || version?.Length > 100 || version?.Any(char.IsControl) == true) version = null;
        if (driver == ProviderDriverKind.Antigravity && AntigravityVersionIsRestricted(version))
            return (ProviderHealth.AntigravityRuntimeIncompatible, [], [], version, null);
        switch (AcpClientDriver.ReadInitializeContract(initialized))
        {
            case AcpInitializeContract.UnsupportedVersion: return (ProviderHealth.AcpProtocolIncompatible, [], [], version, null);
            case AcpInitializeContract.Malformed: return (ProviderHealth.Unverified, [], [], version, null);
        }
        var methods = ReadAcpAuthMethods(initialized);
        var response = await rpc.RequestAsync(AcpClientDriver.BuildSessionNewBody(launch.Remote?.Directory ?? catalogDirectory ?? UserHome, AcpInitializeContract.V1), false, ct);
        var error = Field(response, "error");
        var code = Field(error, "code").ToString();
        var message = Text(error, "message");
        if (driver == ProviderDriverKind.Antigravity ? AntigravityRequiresSignIn(code, message)
            : code == "-32000" || SignedOut().IsMatch(message))
            return (ProviderHealth.SignedOut, [], methods, version, null);
        if (driver == ProviderDriverKind.Antigravity &&
            Text(Field(error, "data"), "details").Contains(AntigravitySocksRequired, StringComparison.Ordinal))
            return (ProviderHealth.ModelCatalogUnavailable, [], methods, version, AntigravityRefreshSocksFailure);
        var session = Field(response, "result");
        if (!AcpClientDriver.IsValidSessionSetup(session, AcpInitializeContract.V1))
            return (ProviderHealth.Unverified, [], methods, version, null);
        if (driver == ProviderDriverKind.Antigravity && !ReportsAntigravityInventory(session))
            return (ProviderHealth.ModelCatalogUnavailable, [], methods, version, null);
        return (driver == ProviderDriverKind.AcpRegistry ? ProviderHealth.ReadyWithUnknownLogin : ProviderHealth.Ready,
            ReadAcpDiscoveredCatalog(driver, session), methods, version, null);
    }

    internal static IReadOnlyList<ModelDescriptor> ReadAcpDiscoveredCatalog(ProviderDriverKind driver, JsonElement session)
    {
        var models = AcpClientDriver.EnumerateConfigChoices(AcpClientDriver.FindSessionConfig(session, "model"))
            .Select(item => Model(driver, Text(item, "value"), Text(item, "name"))).Where(model => model.Id.Length > 0).ToArray();
        if (models.Length == 0)
            models = Models(Field(Field(session, "models"), "availableModels"), driver, item => Text(item, "modelId"), "name").ToArray();
        var active = Text(AcpClientDriver.FindSessionConfig(session, "model"), "currentValue");
        if (active.Length == 0) active = Text(Field(session, "models"), "currentModelId");

        // Antigravity can repeat a model in multiple native option groups. Preserve
        // the first label, while distinct native IDs remain separate choices.
        var choices = driver == ProviderDriverKind.Antigravity
            ? models.DistinctBy(model => model.Id, StringComparer.Ordinal)
            : models.AsEnumerable();
        return choices.Select(model => model.Id == active ? WithAcpModelOptions(model, session) : model).ToArray();
    }

    public async Task<ModelDescriptor?> ReadAcpModelOptionsAsync(ProviderInstanceInfo instance, ModelDescriptor model,
        string directory, string secret, CancellationToken ct,
        ProviderDevice? registeredAcpDevice = null)
    {
        if (instance.Driver is not (ProviderDriverKind.AcpRegistry or ProviderDriverKind.Antigravity)) return null;
        var preview = instance.Configuration?.AcpV2Preview == true;
        if (preview && instance.Driver != ProviderDriverKind.AcpRegistry) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        try
        {
            var launch = await PrepareTurnLaunchAsync(instance, secret, token, registeredAcpDevice,
                registeredAcpDevice is null ? null : directory);
            if (launch is null) return null;
            if (!OperatingSystem.IsWindows() || launch.Remote?.AcpBinding is not null)
                launch = launch with { Environment = new Dictionary<string, string>(launch.Environment) { ["BROWSER"] = "/usr/bin/false" } };
            directory = launch.Remote?.Directory ?? (Directory.Exists(directory) ? directory : UserHome);
            if (preview)
                return await ReadAcpPreviewModelOptionsAsync(launch, model, directory, token);
            using var rpc = new RpcProcess(launch, [], token, directory);
            if (!AcpClientDriver.SupportsInitializeResponse(await InitializeAcpAsync(rpc, token))) return null;
            var session = Field(await rpc.RequestAsync(AcpClientDriver.BuildSessionNewBody(directory, AcpInitializeContract.V1), false, token), "result");
            var sessionId = Text(session, "sessionId");
            if (!AcpClientDriver.IsValidSessionSetup(session, AcpInitializeContract.V1)) return null;
            if (!AcpClientDriver.TryBuildModelRequestBody(session, sessionId, model.Id, out var request, requireEvidence: true)) return null;
            if (request is not null)
            {
                // The model switch returns the full set of config options for the chosen model.
                var result = Field(await rpc.RequestAsync(request, false, token), "result");
                if (Field(result, "configOptions").ValueKind != JsonValueKind.Array ||
                    !AcpClientDriver.HasNoReportedModelConflict(result, model.Id)) return null;
                session = result;
            }
            return ReadReportedAcpModelOptions(model, session);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal static ModelDescriptor? ReadReportedAcpModelOptions(ModelDescriptor model, JsonElement session) =>
        Field(session, "configOptions").ValueKind == JsonValueKind.Array ? WithAcpModelOptions(model, session) : null;

    private static ModelDescriptor WithAcpModelOptions(ModelDescriptor model, JsonElement session)
    {
        var reasoning = AcpClientDriver.FindSessionConfig(session, "thought_level");
        var levels = AcpClientDriver.EnumerateConfigChoices(reasoning).Select(choice =>
            new ModelEffortOption(Text(choice, "value"), Text(choice, "name", "value"), Text(choice, "description")))
            .Where(choice => choice.Id.Length > 0).DistinctBy(choice => choice.Id).ToArray();
        var speed = AcpClientDriver.FindSessionConfig(session, "speed");
        var tiers = AcpClientDriver.EnumerateConfigChoices(speed).Select(choice =>
            new ModelServiceTier(Text(choice, "value"), Text(choice, "name", "value"), Text(choice, "description")))
            .Where(choice => choice.Id.Length > 0).DistinctBy(choice => choice.Id).ToArray();
        var currentEffort = Text(reasoning, "currentValue");
        var currentTier = Text(speed, "currentValue");
        return model with
        {
            EffortLevels = levels.Select(level => level.Id).ToArray(), EffortOptions = levels,
            DefaultEffort = levels.Any(level => level.Id == currentEffort) ? currentEffort : "",
            ServiceTiers = tiers,
            DefaultServiceTier = tiers.Any(tier => tier.Id == currentTier) ? currentTier : null
        };
    }

    private static async Task<JsonElement> InitializeAcpAsync(RpcProcess rpc, CancellationToken ct)
    {
        var response = await rpc.RequestAsync(AcpClientDriver.BuildInitializeBody(1, terminalAuth: true), false, ct);
        return Field(response, "error").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? Field(response, "result") : default;
    }

    private static IReadOnlyList<ProviderAuthMethod> ReadAcpAuthMethods(JsonElement initialized)
    {
        var methods = Field(initialized, "authMethods");
        if (methods.ValueKind != JsonValueKind.Array) return [];
        return methods.EnumerateArray().Take(20).Select(method => new ProviderAuthMethod(
            Text(method, "id"), Text(method, "name", "id"), Text(method, "type"),
            StringArray(Field(method, "args"), item => item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : ""),
            StringArray(Field(method, "vars"), item => Text(item, "name"))))
            .Where(method => method.Id.Length > 0).ToArray();
    }

    public async Task<bool> AuthenticateAcpAsync(ProviderLaunch launch, ProviderAuthMethod method, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        var ct = timeout.Token;
        using var rpc = new RpcProcess(launch, [], ct);
        if (!AcpClientDriver.SupportsInitializeResponse(await InitializeAcpAsync(rpc, ct))) return false;
        var response = await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"authenticate\",\"params\":{\"methodId\":" + Quote(method.Id) + "}", false, ct);
        return Field(response, "result").ValueKind == JsonValueKind.Object;
    }

    private static async Task<(ProviderHealth, IReadOnlyList<ModelDescriptor>)> DetectCliAsync(ProviderDriverKind driver, ProviderLaunch launch, CancellationToken ct)
    {
        string[] args = driver switch
        {
            ProviderDriverKind.Cursor => ["status"],
            ProviderDriverKind.Grok => ["models"],
            _ => ["--version"]
        };
        var result = await RunAsync(launch, args, ct);
        var text = result.Output + "\n" + result.Error;
        if (SignedOut().IsMatch(text))
            return (ProviderHealth.SignedOut, []);
        switch (driver)
        {
            case ProviderDriverKind.Grok:
                var lines = string.Join('\n', text.Split('\n').Select(line => line.TrimStart())
                    .Where(line => line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
                    .Select(line => line[2..]));
                var models = ParseModelLines(lines, driver, id => id.Length > 0);
                var signedIn = text.Contains("you are logged in", StringComparison.OrdinalIgnoreCase)
                    || launch.Environment.ContainsKey("XAI_API_KEY") || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XAI_API_KEY"));
                return (result.ExitCode == 0 && signedIn ? ProviderHealth.Ready : ProviderHealth.Unverified, models);
            case ProviderDriverKind.Cursor:
                return (result.ExitCode == 0 && Regex.IsMatch(text, @"(?i)\b(logged in|signed in|authenticated)\b") ? ProviderHealth.Ready : ProviderHealth.Unverified,
                    [Model(driver, "auto", "Auto")]);
            default:
                return (ProviderHealth.Unverified, []);
        }
    }

    private static bool IsLocalClaudeGateway(ProviderLaunch launch) =>
        launch.Remote is null && IsLocalClaudeGateway(launch, Environment.GetEnvironmentVariable("ANTHROPIC_BASE_URL"));

    internal static bool IsLocalClaudeGateway(ProviderLaunch launch, string? inheritedBaseUrl)
    {
        if (launch.Remote is not null) return false;
        const string key = "ANTHROPIC_BASE_URL";
        var baseUrl = launch.Environment.TryGetValue(key, out var configured) ? configured :
            launch.RemovedEnvironment.Contains(key) ? null : inheritedBaseUrl;
        return TryServerUri(baseUrl?.Trim() ?? "", out var uri) && uri is not null && uri.Host.Length > 0 &&
            !string.Equals(uri.Host.TrimEnd('.'), "api.anthropic.com", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<JsonElement> ReadClaudeEffortSettingsAsync(RpcProcess rpc, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(1.5));
        try
        {
            var token = timeout.Token;
            await rpc.SendAsync("{\"type\":\"control_request\",\"request_id\":\"effort-settings\",\"request\":{\"subtype\":\"get_settings\"}}", token);
            while (await rpc.ReadLineAsync(token) is { } line)
            {
                if (TryReadClaudeProbeReply(line, "effort-settings", out var settings))
                    return settings;
            }
        }
        catch (OperationCanceledException) { /* Optional request must not discard initialized models. */ }
        catch (IOException) { /* Older CLIs may close the pipe instead of replying. */ }
        return default;
    }

    // Stream JSON also contains notifications and other replies. Neither may
    // contribute capability evidence, even if their nested fields look similar.
    private static bool TryReadClaudeProbeReply(string line, string requestId, out JsonElement payload,
        bool allowLegacyUntypedSuccess = false)
    {
        payload = default;
        var envelope = Json(line);
        if (Text(envelope, "type") != "control_response") return false;
        var response = Field(envelope, "response");
        if (Text(response, "request_id") != requestId) return false;

        switch (Text(response, "subtype"))
        {
            case "" when allowLegacyUntypedSuccess && Field(response, "subtype").ValueKind == JsonValueKind.Undefined:
                // Older initialize fixtures/clients omit the subtype on success.
                if (Field(response, "error").ValueKind != JsonValueKind.Undefined) return false;
                goto case "success";
            case "success":
                payload = Field(response, "response");
                return true;
            case "error":
                return true; // A terminal rejection, not evidence or a retry.
            default:
                return false;
        }
    }

    private static HttpRequestMessage OpenCodeProbeRequest(Uri url, string path, string password)
    {
        // Keep both requests on the configured origin and base path, through the
        // same redirect-disabled client. Never use an endpoint supplied by a response.
        var request = new HttpRequestMessage(HttpMethod.Get, url.AbsoluteUri.TrimEnd('/') + path);
        if (password.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password)));
        return request;
    }

    private static bool IsOpenCodeAuthRejection(HttpStatusCode code) =>
        code is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized;

    private static async Task<JsonDocument?> ReadOpenCodeProbeJsonAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > maxBytes) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var body = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (body.Length + count > maxBytes) return null;
            body.Write(buffer, 0, count);
        }
        body.Position = 0;
        return await JsonDocument.ParseAsync(body, cancellationToken: ct);
    }

    [GeneratedRegex(@"\Av?[0-9]+(?:\.[0-9]+){0,2}(?:-[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?(?:\+[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex OpenCodeServerVersion();

    private static IReadOnlyList<ModelDescriptor> ParseModelLines(string output, ProviderDriverKind driver, Func<string, bool> predicate) =>
        output.Split('\n').Select(line => line.Trim().Split([' ', '\t'], 2)[0])
            .Where(id => predicate(id) && id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or '/' or ':'))
            .Distinct(StringComparer.Ordinal).Select(id => Model(driver, id, null) with
            {
                SubProvider = driver == ProviderDriverKind.OpenCode ? id.Split('/')[0] : null
            }).ToArray();

    private static string[] StringArray(JsonElement array, Func<JsonElement, string> value) =>
        array.ValueKind == JsonValueKind.Array ? array.EnumerateArray().Select(value).Where(item => item.Length > 0).ToArray() : [];

    private static string Quote(string value) => JsonSerializer.Serialize(value, LiberCodeJsonContext.Default.String);
}
