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
    private static readonly HttpClient OpenCodeClient = new(new HttpClientHandler { AllowAutoRedirect = false });

    public async Task<ProviderDetection> DetectAsync(ProviderInstanceInfo instance, string secret, CancellationToken cancellationToken = default,
        bool checkModelUpdateChannel = false)
    {
        var config = instance.Configuration ?? new();
        ProviderLaunch? launch = null;
        IReadOnlyList<ProviderAuthMethod>? authMethods = null;
        Version? modelVersion = null;
        ProviderModelUpdateChannel? updateChannel = null;
        var live = instance.Driver is ProviderDriverKind.Codex or ProviderDriverKind.Claude
            ? _modelManifest.Current.Catalog(instance.Driver) : null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        var ct = timeout.Token;
        try
        {
            if (Validate(instance.Driver, config, secret) is not null)
                return Result(ProviderHealth.Misconfigured);
            if (instance.Driver == ProviderDriverKind.OpenCode && TryServerUri(config.ServerUrl, out var server))
            {
                var (state, models) = await ReadOpenCodeServerAsync(server!, secret, ct);
                return Result(state, models);
            }
            if (instance.Driver == ProviderDriverKind.Cursor && config.LoginMethod == "sdk")
            {
                launch = CursorSdkLaunch("check", config);
                if (launch is null) return Result(ProviderHealth.Missing);
                try { await VerifyCursorSdkRuntimeAsync(launch with { Arguments = [] }, ct); }
                catch (CursorSdkRuntimeException failure)
                {
                    return Result(failure.Problem == CursorSdkRuntimeProblem.BelowMinimum
                        ? ProviderHealth.RuntimeIncompatible : ProviderHealth.Unverified);
                }
                var (state, models) = await ReadCursorSdkStatusAsync(CursorSdkKey(OwnedCredentialId(instance), secret), ct);
                return Result(state, models);
            }
            launch = CreateLaunch(instance, secret, forTurn: false);
            if (launch is null)
                return Result(config.RemoteHost.Length > 0 ? ProviderHealth.RemoteUnavailable : ProviderHealth.Missing);
            if (launch.Remote is not null)
            {
                var (resolved, remoteHealth) = await ResolveRemoteProviderAsync(launch, ct);
                launch = resolved;
                if (launch is null) return Result(remoteHealth);
            }
            if (instance.Driver is ProviderDriverKind.AcpRegistry or ProviderDriverKind.Antigravity)
            {
                var acp = await DetectAcpAsync(instance.Driver, launch, ct);
                authMethods = acp.Methods;
                return Result(acp.Health, acp.Models);
            }
            if (instance.Driver is ProviderDriverKind.Claude or ProviderDriverKind.Codex)
                modelVersion = await ReadCliModelCompatibilityVersionAsync(instance.Driver, launch, ct);
            var (health, inventory) = instance.Driver switch
            {
                ProviderDriverKind.Codex => await DetectCodexAsync(
                    CodexAppServerStartup.ForStartupProbe(launch, ParseArguments(config.LaunchArguments)), ct),
                ProviderDriverKind.Muse => await DetectMuseAsync(launch, ct),
                ProviderDriverKind.Pi => await DetectPiAsync(launch with { Arguments = ParseArguments(config.LaunchArguments) }, ct),
                _ => await DetectCliAsync(instance.Driver, launch, modelVersion, ct)
            };
            if (checkModelUpdateChannel && modelVersion is not null &&
                GetProviderModelUpdateRequirements(instance.Driver, modelVersion, inventory, live).Count > 0)
                updateChannel = await ReadModelUpdateChannelAsync(instance.Driver, launch, ct);
            return Result(health, inventory);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return Result(ProviderHealth.Unverified); }
        catch (Exception ex) when (ex is Win32Exception or IOException or JsonException or HttpRequestException
                                   or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return Result(ProviderHealth.Unverified);
        }

        ProviderDetection Result(ProviderHealth status, IReadOnlyList<ModelDescriptor>? inventory = null)
        {
            var available = status is ProviderHealth.Ready or ProviderHealth.ReadyWithUnknownLogin or ProviderHealth.SignedOut
                or ProviderHealth.ModelCatalogUnavailable || launch is not null;
            var models = status is ProviderHealth.Ready or ProviderHealth.ReadyWithUnknownLogin
                ? ApplyProviderModelManifest(instance, modelVersion, inventory ?? [], live)
                    .Concat(ConfiguredModels(instance)).DistinctBy(model => model.Id).ToArray() : [];
            var requirements = GetProviderModelUpdateRequirements(instance.Driver, modelVersion, inventory ?? [], live);
            var newModelIds = NewProviderModelIds(instance.Driver, models, live, DateTimeOffset.UtcNow);
            var updated = instance with
            {
                IsAvailable = available, IsAuthenticated = status == ProviderHealth.Ready, Models = models,
                ModelUpdateRequirements = requirements.Count > 0 ? requirements : null,
                ModelUpdateChannel = updateChannel, NewModelIds = newModelIds.Count > 0 ? newModelIds : null
            };
            return new(updated, status, launch?.Executable ?? "", authMethods);
        }
    }

    private static async Task<(ProviderHealth, IReadOnlyList<ModelDescriptor>)> DetectCodexAsync(ProviderLaunch launch, CancellationToken ct)
    {
        using var rpc = new RpcProcess(launch, ["app-server"], ct);
        if (!await InitializeCodexAsync(rpc, ct)) return (ProviderHealth.Unverified, []);
        var account = Field(await rpc.RequestAsync("\"method\":\"account/read\",\"params\":{}", false, ct), "result");
        return await ReadCodexCatalogAsync(account, (cursor, token) =>
        {
            var args = cursor.Length == 0 ? "{\"limit\":100}" : "{\"limit\":100,\"cursor\":" + Quote(cursor) + "}";
            return rpc.RequestAsync("\"method\":\"model/list\",\"params\":" + args, false, token);
        }, ct);
    }

    internal static async Task<(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models)> ReadCodexCatalogAsync(
        JsonElement account, Func<string, CancellationToken, Task<JsonElement>> fetchPage, CancellationToken ct)
    {
        if (Field(account, "account").ValueKind == JsonValueKind.Null && Field(account, "requiresOpenaiAuth").ValueKind == JsonValueKind.True)
            return (ProviderHealth.SignedOut, []);
        if (account.ValueKind != JsonValueKind.Object)
            return (ProviderHealth.Unverified, []);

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
                return (Field(account, "account").ValueKind == JsonValueKind.Object || inventory.Count > 0
                    ? ProviderHealth.Ready : ProviderHealth.Unverified, inventory);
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

    private static async Task<(ProviderHealth, IReadOnlyList<ModelDescriptor>)> DetectMuseAsync(ProviderLaunch launch, CancellationToken ct)
    {
        launch = PrepareMuseLaunch(launch);
        var version = await RunAsync(launch, ["--version"], ct);
        if (version.ExitCode != 0) return (ProviderHealth.Unverified, []);
        using var rpc = new RpcProcess(launch, ["serve", "--disable-shell", "--disable-write", "--no-session-log"], ct);
        var initialized = await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"initialize\",\"params\":{\"clientInfo\":{\"name\":\"libercode\",\"title\":\"LiberCode\",\"version\":\"1\"},\"capabilities\":{\"requestedCapabilities\":[]}}", false, ct);
        if (Field(initialized, "result").ValueKind != JsonValueKind.Object) return (ProviderHealth.Unverified, []);
        await rpc.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"initialized\"}", ct);
        var result = Field(await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"model/list\",\"params\":{}", false, ct), "result");
        var inventory = Models(Field(result, "models"), ProviderDriverKind.Muse, item => Text(item, "modelId"), "displayLabel");
        // MSP can return a cached catalogue even when signed out.
        return (inventory.Count > 0 ? ProviderHealth.ReadyWithUnknownLogin : ProviderHealth.Unverified, inventory);
    }

    private static async Task<(ProviderHealth, IReadOnlyList<ModelDescriptor>)> DetectPiAsync(ProviderLaunch launch, CancellationToken ct)
    {
        if (launch.Arguments.Any(ConflictsWithPiStartup)) return (ProviderHealth.Misconfigured, []);
        // A short-lived probe must not interrupt an OAuth token refresh or ask to trust
        // a project. It performs a status handshake, then reads the local catalog.
        var args = launch.Arguments.Contains("--offline")
            ? new[] { "--mode", "rpc", "--no-session", "--no-approve" }
            : new[] { "--mode", "rpc", "--no-session", "--no-approve", "--offline" };
        using var rpc = new RpcProcess(launch, args, ct);
        var status = await rpc.RequestAsync("\"type\":\"get_state\"", true, ct);
        if (Field(status, "success").ValueKind != JsonValueKind.True)
            return (ProviderHealth.Unverified, []);
        var catalog = await rpc.RequestAsync("\"type\":\"get_available_models\"", true, ct);
        if (Field(catalog, "success").ValueKind != JsonValueKind.True)
            return (ProviderHealth.Unverified, []);
        var result = Field(catalog, "data");
        var models = Models(Field(result, "models"), ProviderDriverKind.Pi, item =>
        {
            var id = Text(item, "id");
            var provider = Text(item, "provider");
            return id.Length > 0 && provider.Length > 0 ? $"{provider}/{id}" : "";
        }, "name");
        return (models.Count > 0 ? ProviderHealth.Ready : Field(result, "models").ValueKind == JsonValueKind.Array
            ? ProviderHealth.SignedOut : ProviderHealth.Unverified, models);
    }

    private static async Task<(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models, IReadOnlyList<ProviderAuthMethod> Methods)> DetectAcpAsync(ProviderDriverKind driver, ProviderLaunch launch, CancellationToken ct)
    {
        // Suppress opportunistic browser opening during background health checks.
        if (!OperatingSystem.IsWindows())
            launch = launch with { Environment = new Dictionary<string, string>(launch.Environment) { ["BROWSER"] = "/usr/bin/false" } };
        using var rpc = new RpcProcess(launch, [], ct);
        var initialized = await InitializeAcpAsync(rpc, ct);
        if (initialized.ValueKind != JsonValueKind.Object)
            return (ProviderHealth.Unverified, [], []);
        var methods = ReadAcpAuthMethods(initialized);
        var response = await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"session/new\",\"params\":{\"cwd\":" + Quote(launch.Remote?.Directory ?? UserHome) + ",\"mcpServers\":[]}", false, ct);
        var error = Field(response, "error");
        if (Field(error, "code").ToString() == "-32000" || SignedOut().IsMatch(Text(error, "message")))
            return (ProviderHealth.SignedOut, [], methods);
        var session = Field(response, "result");
        if (Text(session, "sessionId").Length == 0)
            return (ProviderHealth.Unverified, [], methods);
        var models = AcpClientDriver.EnumerateConfigChoices(AcpClientDriver.FindSessionConfig(session, "model"))
            .Select(item => Model(driver, Text(item, "value"), Text(item, "name"))).Where(model => model.Id.Length > 0).ToArray();
        if (models.Length == 0)
            models = Models(Field(Field(session, "models"), "availableModels"), driver, item => Text(item, "modelId"), "name").ToArray();
        var active = Text(AcpClientDriver.FindSessionConfig(session, "model"), "currentValue");
        if (active.Length == 0) active = Text(Field(session, "models"), "currentModelId");
        return (driver == ProviderDriverKind.AcpRegistry ? ProviderHealth.ReadyWithUnknownLogin : ProviderHealth.Ready,
            models.Select(model => model.Id == active ? WithAcpModelOptions(model, session) : model).ToArray(), methods);
    }

    public async Task<ModelDescriptor?> ReadAcpModelOptionsAsync(ProviderInstanceInfo instance, ModelDescriptor model,
        string directory, string secret, CancellationToken ct)
    {
        if (instance.Driver is not (ProviderDriverKind.AcpRegistry or ProviderDriverKind.Antigravity)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        try
        {
            var launch = await PrepareTurnLaunchAsync(instance, secret, token);
            if (launch is null) return null;
            if (!OperatingSystem.IsWindows())
                launch = launch with { Environment = new Dictionary<string, string>(launch.Environment) { ["BROWSER"] = "/usr/bin/false" } };
            directory = launch.Remote?.Directory ?? (Directory.Exists(directory) ? directory : UserHome);
            using var rpc = new RpcProcess(launch, [], token, directory);
            if ((await InitializeAcpAsync(rpc, token)).ValueKind != JsonValueKind.Object) return null;
            var session = Field(await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"session/new\",\"params\":{\"cwd\":" +
                Quote(directory) + ",\"mcpServers\":[]}", false, token), "result");
            var sessionId = Text(session, "sessionId");
            if (sessionId.Length == 0) return null;
            if (AcpClientDriver.BuildModelRequestBody(session, sessionId, model.Id) is { } request)
            {
                // The model switch returns the full set of config options for the chosen model.
                var result = Field(await rpc.RequestAsync(request, false, token), "result");
                if (Field(result, "configOptions").ValueKind != JsonValueKind.Array) return null;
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
        var initialized = Field(await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":1,\"clientCapabilities\":{\"auth\":{\"terminal\":true}}}", false, ct), "result");
        return AcpClientDriver.SupportsInitializeResponse(initialized) ? initialized : default;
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
        if ((await InitializeAcpAsync(rpc, ct)).ValueKind != JsonValueKind.Object) return false;
        var response = await rpc.RequestAsync("\"jsonrpc\":\"2.0\",\"method\":\"authenticate\",\"params\":{\"methodId\":" + Quote(method.Id) + "}", false, ct);
        return Field(response, "result").ValueKind == JsonValueKind.Object;
    }

    private static async Task<(ProviderHealth, IReadOnlyList<ModelDescriptor>)> DetectCliAsync(ProviderDriverKind driver, ProviderLaunch launch, Version? modelVersion, CancellationToken ct)
    {
        var args = driver switch
        {
            ProviderDriverKind.Claude => new[] { "auth", "status" },
            ProviderDriverKind.Cursor => ["status"],
            ProviderDriverKind.Grok => ["models"],
            ProviderDriverKind.Kiro => ["whoami", "--format", "json"],
            ProviderDriverKind.Fx => ["status", "--json"],
            ProviderDriverKind.OpenCode => ["auth", "list"],
            _ => ["--version"]
        };
        var result = await RunAsync(launch, args, ct);
        var text = result.Output + "\n" + result.Error;
        var json = Json(result.Output.Trim());
        if (SignedOut().IsMatch(text))
            return (ProviderHealth.SignedOut, []);
        switch (driver)
        {
            case ProviderDriverKind.Claude:
                var loggedIn = Field(json, "loggedIn").ValueKind;
                if (loggedIn == JsonValueKind.False) return (ProviderHealth.SignedOut, []);
                if (loggedIn != JsonValueKind.True || result.ExitCode != 0) return (ProviderHealth.Unverified, []);
                return (ProviderHealth.Ready, await ReadClaudeModelsAsync(launch, modelVersion, ct,
                    allowBundledFallback: !HasClaudeEndpointOverride(launch)));
            case ProviderDriverKind.Kiro:
                var account = Field(Json(result.Output.TrimStart().Split('\n')[0]), "account");
                if (account.ValueKind == JsonValueKind.Null) return (ProviderHealth.SignedOut, []);
                if (result.ExitCode != 0 || account.ValueKind != JsonValueKind.Object) return (ProviderHealth.Unverified, []);
                var listing = await RunAsync(launch, ["chat", "--list-models", "--format", "json"], ct);
                return (ProviderHealth.Ready, Models(Field(Json(listing.Output), "models"), driver, item => Text(item, "model_id"), "model_name"));
            case ProviderDriverKind.Fx:
                var auth = Text(json, "auth");
                var defaultModel = Text(json, "model");
                return (auth == "missing" ? ProviderHealth.SignedOut : auth.Length > 0 ? ProviderHealth.Ready : ProviderHealth.Unverified,
                    defaultModel.Length > 0 ? [Model(driver, defaultModel, null)] : []);
            case ProviderDriverKind.Grok:
                var lines = string.Join('\n', text.Split('\n').Select(line => line.TrimStart())
                    .Where(line => line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
                    .Select(line => line[2..]));
                var models = ParseModelLines(lines, driver, id => id.Length > 0);
                var signedIn = text.Contains("you are logged in", StringComparison.OrdinalIgnoreCase)
                    || launch.Environment.ContainsKey("XAI_API_KEY") || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XAI_API_KEY"));
                return (result.ExitCode == 0 && signedIn ? ProviderHealth.Ready : ProviderHealth.Unverified, models);
            case ProviderDriverKind.OpenCode:
                if (text.Contains("0 credentials", StringComparison.OrdinalIgnoreCase)) return (ProviderHealth.SignedOut, []);
                if (result.ExitCode != 0) return (ProviderHealth.Unverified, []);
                var list = await RunAsync(launch, ["models"], ct);
                var openCodeModels = ParseModelLines(list.Output, driver, id => id.Count(ch => ch == '/') == 1);
                return (list.ExitCode == 0 && openCodeModels.Count > 0 ? ProviderHealth.Ready : ProviderHealth.Unverified, openCodeModels);
            case ProviderDriverKind.Cursor:
                return (result.ExitCode == 0 && Regex.IsMatch(text, @"(?i)\b(logged in|signed in|authenticated)\b") ? ProviderHealth.Ready : ProviderHealth.Unverified,
                    [Model(driver, "auto", "Auto")]);
            default:
                return (ProviderHealth.Unverified, []);
        }
    }

    private static async Task<IReadOnlyList<ModelDescriptor>> ReadClaudeModelsAsync(
        ProviderLaunch launch, Version? version, CancellationToken ct, bool allowBundledFallback)
    {
        // Initialize the control stream without sending a prompt. Probe-only settings never affect turns.
        var (probeLaunch, args) = PrepareClaudeModelProbe(launch);
        using var defaults = CancellationTokenSource.CreateLinkedTokenSource(ct);
        defaults.CancelAfter(TimeSpan.FromSeconds(7));
        var token = defaults.Token;
        try
        {
            using var rpc = new RpcProcess(probeLaunch, args, token);
            await rpc.SendAsync("{\"type\":\"control_request\",\"request_id\":\"models\",\"request\":{\"subtype\":\"initialize\"}}", token);
            while (await rpc.ReadLineAsync(token) is { } line)
            {
                if (!TryReadClaudeProbeReply(line, "models", out var initialization, allowLegacyUntypedSuccess: true)) continue;
                if (initialization.ValueKind != JsonValueKind.Object) break;
                var settings = version >= new Version(2, 1, 261)
                    ? await ReadClaudeEffortSettingsAsync(rpc, token) : default;
                ct.ThrowIfCancellationRequested();
                return CreateClaudeCatalog(initialization, version, settings, allowBundledFallback);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        return CreateClaudeCatalog(default, version, allowBundledFallback: allowBundledFallback);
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

    internal static async Task<(ProviderHealth, IReadOnlyList<ModelDescriptor>)> ReadOpenCodeServerAsync(Uri url, string password,
        CancellationToken ct, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url.AbsoluteUri.TrimEnd('/') + "/provider"));
        if (password.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password)));
        using var response = await (client ?? OpenCodeClient).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) return (ProviderHealth.SignedOut, []);
        if (!response.IsSuccessStatusCode) return (ProviderHealth.Unverified, []);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var connectedProviders = Field(json.RootElement, "connected");
        if (connectedProviders.ValueKind != JsonValueKind.Array ||
            connectedProviders.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
            return (ProviderHealth.Unverified, []);
        if (Field(json.RootElement, "all") is not { ValueKind: JsonValueKind.Array } providers)
            return (ProviderHealth.Unverified, []);
        var connected = StringArray(connectedProviders, item => item.GetString() ?? "").ToHashSet(StringComparer.Ordinal);
        if (connected.Count == 0) return (ProviderHealth.SignedOut, []);
        var inventory = new List<ModelDescriptor>();
        foreach (var provider in providers.EnumerateArray())
        {
            var name = Text(provider, "id");
            if (!connected.Contains(name) || Field(provider, "models") is not { ValueKind: JsonValueKind.Object } models) continue;
            var label = Text(provider, "name", "id");
            inventory.AddRange(models.EnumerateObject().Select(model => Model(ProviderDriverKind.OpenCode, $"{name}/{model.Name}", Text(model.Value, "name")) with
            {
                SubProvider = label
            }));
        }
        return (inventory.Count > 0 ? ProviderHealth.Ready : ProviderHealth.ModelCatalogUnavailable, inventory);
    }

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
