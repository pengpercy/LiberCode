using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LiberCode.Contracts;

namespace LiberCode.Providers;

internal sealed record CursorSdkCredential(string Key, long ExpiresAt);
internal sealed record CursorSdkLoginRequest(string DisplayName);
internal sealed record CursorSdkTurnInput(string Cwd, string StoreDirectory, string Prompt, string ModelId,
    string RuntimeMode, string Mode, string? AgentId, IReadOnlyList<CursorSdkImage> Images, ProviderOrchestrator? Orchestrator,
    string ProviderInstanceId, string? ConversationOwnerId);
internal sealed record CursorSdkImage(string Data, string MimeType);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CursorSdkCredential))]
[JsonSerializable(typeof(CursorSdkLoginRequest))]
[JsonSerializable(typeof(CursorSdkTurnInput))]
internal partial class CursorSdkJson : JsonSerializerContext;

public enum CursorSdkRuntimeProblem { Missing, BelowMinimum, Unverified }

public sealed class CursorSdkRuntimeException(CursorSdkRuntimeProblem problem) : InvalidOperationException(
    problem switch
    {
        CursorSdkRuntimeProblem.Missing => "Node.js is not available. Cursor SDK requires Node.js 22.13 or later.",
        CursorSdkRuntimeProblem.BelowMinimum => "The installed Node.js is too old. Cursor SDK requires Node.js 22.13 or later.",
        _ => "Could not verify the Node.js version. Cursor SDK requires Node.js 22.13 or later."
    })
{
    public CursorSdkRuntimeProblem Problem { get; } = problem;
}

public sealed partial class ProviderSetup
{
    public const string CursorSdkVersion = "1.5.2";
    internal const int CursorSdkMaxManifestBytes = 256 * 1024;
    private static readonly byte[] CursorSdkReadyBytes = Encoding.UTF8.GetBytes(CursorSdkVersion);
    private static readonly HttpClient CursorHttp = new(new HttpClientHandler { AllowAutoRedirect = false });
    private static readonly SemaphoreSlim CursorSdkInstallGate = new(1);
    private string CursorSdkRoot => Path.Combine(dataDirectory, "cursor-sdk", CursorSdkVersion);
    private ProviderSecrets CursorSdkCredentials => new(Path.Combine(dataDirectory, "provider-credentials"));
    private string CursorSdkScript => Path.Combine(CursorSdkRoot, "cursor-sdk.mjs");
    private string CursorSdkReceipt => Path.Combine(CursorSdkRoot, "ready");
    private string CursorSdkPackage => Path.Combine(CursorSdkRoot, "node_modules", "@cursor", "sdk", "package.json");
    public bool HasCursorSdk => HasPinnedCursorSdkFiles() && FindCommand("node") is not null;

    internal bool HasPinnedCursorSdkFiles()
    {
        try
        {
            return File.Exists(CursorSdkScript) &&
                ReadBoundedCursorSdkMetadata(CursorSdkReceipt, CursorSdkReadyBytes.Length) is { } receipt &&
                receipt.AsSpan().SequenceEqual(CursorSdkReadyBytes) &&
                HasPinnedCursorSdkManifest();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // A damaged or missing cache is an uninstalled SDK, not a probe failure.
            return false;
        }
    }

    private bool HasPinnedCursorSdkManifest()
    {
        if (ReadBoundedCursorSdkMetadata(CursorSdkPackage, CursorSdkMaxManifestBytes) is not { } metadata) return false;
        using var manifest = JsonDocument.Parse(metadata);
        return Text(manifest.RootElement, "name") == "@cursor/sdk" &&
            Text(manifest.RootElement, "version") == CursorSdkVersion;
    }

    private static byte[]? ReadBoundedCursorSdkMetadata(string path, int maximumBytes)
    {
        using var file = File.OpenRead(path);
        var length = file.Length;
        if (length <= 0 || length > maximumBytes) return null;
        var bytes = new byte[(int)length];
        if (file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) != bytes.Length) return null;
        // Read from the same handle and reject trailing bytes added after the
        // length check; the metadata parser never sees an unbounded stream.
        return file.ReadByte() < 0 ? bytes : null;
    }

    public Task InstallCursorSdkAsync(CancellationToken cancellationToken) =>
        InstallCursorSdkAsync(FindCommand("node"), cancellationToken);

    internal async Task InstallCursorSdkAsync(string? node, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        var ct = timeout.Token;
        await CursorSdkInstallGate.WaitAsync(ct);
        try
        {
            if (node is null) throw new CursorSdkRuntimeException(CursorSdkRuntimeProblem.Missing);
            var environment = new Dictionary<string, string> { ["PATH"] = SearchPath };
            await VerifyCursorSdkRuntimeAsync(new(node, [], environment), ct);
            if (HasPinnedCursorSdkFiles()) return;
            Directory.CreateDirectory(CursorSdkRoot);
            // A stale marker must not make a partially repaired package launchable.
            File.Delete(CursorSdkReceipt);
            var npm = FindNpm(environment);
            var installed = await RunAsync(npm, ["install", "--prefix", CursorSdkRoot, "--no-audit", "--no-fund", "--no-save", "--", $"@cursor/sdk@{CursorSdkVersion}"], ct);
            if (installed.ExitCode != 0 || !File.Exists(CursorSdkPackage)) throw new InvalidOperationException("Could not install the Cursor SDK.");
            ct.ThrowIfCancellationRequested();
            if (!HasPinnedCursorSdkManifest()) throw new InvalidDataException("Unexpected Cursor SDK package identity.");
            RefreshCursorSdkBridge();
            var checkedModule = await RunAsync(new(node, [], environment), [CursorSdkScript, "check"], ct);
            if (checkedModule.ExitCode != 0 || Text(Json(checkedModule.Output.Trim()), "type") != "ready")
                throw new InvalidOperationException("Node.js could not load the Cursor SDK.");
            var staging = CursorSdkReceipt + $".{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(staging, CursorSdkVersion, ct);
                ct.ThrowIfCancellationRequested();
                File.Move(staging, CursorSdkReceipt, overwrite: true);
            }
            finally { File.Delete(staging); }
        }
        finally { CursorSdkInstallGate.Release(); }
    }

    private static async Task VerifyCursorSdkRuntimeAsync(ProviderLaunch node, CancellationToken ct)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
        probe.CancelAfter(TimeSpan.FromSeconds(5));
        var token = probe.Token;
        try
        {
            using var process = Process.Start(StartInfo(node, ["--version"])) ??
                throw new CursorSdkRuntimeException(CursorSdkRuntimeProblem.Unverified);
            using var stop = token.Register(() => ProviderProcess.Stop(process));
            // Node emits one short SemVer line. Do not capture arbitrary
            // output or include executable-provided text in diagnostics.
            var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            try
            {
                var output = new char[65];
                var read = await process.StandardOutput.ReadBlockAsync(output.AsMemory(), token);
                if (read == output.Length) throw new CursorSdkRuntimeException(CursorSdkRuntimeProblem.Unverified);
                await Task.WhenAll(process.WaitForExitAsync(token), stderr);
                if (process.ExitCode != 0) throw new CursorSdkRuntimeException(CursorSdkRuntimeProblem.Unverified);
                var text = new string(output, 0, read).Trim();
                if (text.StartsWith('v')) text = text[1..];
                if (!Version.TryParse(text, out var version) || version.Build < 0 || version.Revision >= 0)
                    throw new CursorSdkRuntimeException(CursorSdkRuntimeProblem.Unverified);
                if (version < new Version(22, 13, 0))
                    throw new CursorSdkRuntimeException(CursorSdkRuntimeProblem.BelowMinimum);
            }
            finally
            {
                ProviderProcess.Stop(process);
                try { await stderr; }
                catch (Exception error) when (error is IOException or OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new CursorSdkRuntimeException(CursorSdkRuntimeProblem.Unverified);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new CursorSdkRuntimeException(CursorSdkRuntimeProblem.Unverified);
        }
    }

    public async Task<bool> LoginCursorSdkAsync(string instanceId, string displayName, Action<Uri> onAuthorization, CancellationToken cancellationToken,
        ProviderConfiguration? configuration = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        if (configuration is { } configured &&
            (configured.RemoteHost.Length != 0 || ValidateProxySettings(configured.Proxy) is not null))
            throw new InvalidOperationException("Cursor SDK requires a valid local configuration.");
        var launch = CursorSdkLaunch("login", configuration) ?? throw new InvalidOperationException("Cursor SDK is not installed.");
        await VerifyCursorSdkRuntimeAsync(launch with { Arguments = [] }, ct);
        using var rpc = new RpcProcess(launch, [], ct);
        await rpc.SendAsync(JsonSerializer.Serialize(new CursorSdkLoginRequest(displayName), CursorSdkJson.Default.CursorSdkLoginRequest), ct);
        while (await rpc.ReadLineAsync(ct) is { } line)
        {
            var frame = Json(line);
            switch (Text(frame, "type"))
            {
                case "authorization":
                    if (Uri.TryCreate(Text(frame, "url"), UriKind.Absolute, out var link) && link.Scheme == Uri.UriSchemeHttps
                        && link.UserInfo.Length == 0 && (link.Host is "cursor.com" or "www.cursor.com"))
                        onAuthorization(link);
                    else return false;
                    break;
                case "credential":
                    var key = Text(frame, "key");
                    var expiresAt = Field(frame, "expiresAt");
                    if (key.Length == 0 || expiresAt.ValueKind != JsonValueKind.Number || !expiresAt.TryGetInt64(out var expiry)) return false;
                    var (state, _) = await ReadCursorSdkStatusAsync(key, configuration, ct);
                    if (state != ProviderHealth.Ready) return false;
                    ct.ThrowIfCancellationRequested();
                    CursorSdkCredentials.Write(CursorSdkSecretId(instanceId), JsonSerializer.Serialize(new CursorSdkCredential(key, expiry), CursorSdkJson.Default.CursorSdkCredential));
                    return true;
                case "error":
                    return false;
            }
        }
        return false;
    }

    public void LogoutCursorSdk(string instanceId) => CursorSdkCredentials.Write(CursorSdkSecretId(instanceId), "");

    private static string CursorSdkSecretId(string instanceId) => "cursor-sdk:" + instanceId;

    private string CursorSdkKey(string instanceId, string configured) => CursorSdkCredentialSource(instanceId, configured).Key;

    private (string Key, bool Browser) CursorSdkCredentialSource(string instanceId, string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return (configured.Trim(), false);
        var stored = CursorSdkCredentials.Read(CursorSdkSecretId(instanceId));
        if (stored.Length > 0 && JsonSerializer.Deserialize(stored, CursorSdkJson.Default.CursorSdkCredential) is { } credential
            && credential.ExpiresAt > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            return (credential.Key, true);
        return (Environment.GetEnvironmentVariable("CURSOR_API_KEY")?.Trim() ?? "", false);
    }

    private ProviderLaunch? CursorSdkLaunch(string action, ProviderConfiguration? configuration)
    {
        if (!HasCursorSdk || FindCommand("node") is not { } node) return null;
        RefreshCursorSdkBridge();
        var launch = new ProviderLaunch(node, [CursorSdkScript, action], new Dictionary<string, string>
        {
            ["PATH"] = SearchPath, ["CURSOR_BACKEND_URL"] = "https://api.cursor.com", ["CURSOR_WEBSITE_URL"] = "https://cursor.com"
        });
        return DecorateLocalLaunch(launch, ProviderDriverKind.Cursor, configuration ?? new());
    }

    private void RefreshCursorSdkBridge()
    {
        using var script = typeof(ProviderSetup).Assembly.GetManifestResourceStream("LiberCode.Providers.cursor-sdk.mjs")
            ?? throw new InvalidOperationException("Cursor SDK adapter is missing.");
        using var buffer = new MemoryStream();
        script.CopyTo(buffer);
        var current = buffer.ToArray();
        if (File.Exists(CursorSdkScript) && File.ReadAllBytes(CursorSdkScript).AsSpan().SequenceEqual(current)) return;
        // Upgrade the bridge independently of the pinned SDK package and preserve active sessions.
        var staging = CursorSdkScript + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(staging, current);
            File.Move(staging, CursorSdkScript, overwrite: true);
        }
        finally { File.Delete(staging); }
    }

    private ProviderLaunch? CreateCursorSdkTurn(ProviderInstanceInfo instance, string secret)
    {
        var launch = CursorSdkLaunch("worker", instance.Configuration);
        if (launch is null) return null;
        var key = CursorSdkKey(OwnedCredentialId(instance), secret);
        if (key.Length == 0) return null;
        var environment = new Dictionary<string, string>(launch.Environment) { ["LIBERCODE_CURSOR_KEY"] = key };
        return launch with { Environment = environment };
    }

    private static readonly TimeSpan CursorSdkStatusRequestTimeout = TimeSpan.FromSeconds(15);

    private const string CursorSdkMissingKey = "请登录 Grok Build，或在提供方设置中添加 CURSOR_API_KEY。";
    private const string CursorSdkInvalidKey = "Cursor SDK 身份验证失败。请检查 CURSOR_API_KEY。";
    private const string CursorSdkExpiredLogin = "Grok Build 登录已过期或被拒绝。请在提供方设置中重新登录。";
    private const string CursorSdkPaidKey = "需要付费套餐才能在 LiberCode 中使用 Grok Build。请升级 CURSOR_API_KEY 所属账号，或使用付费账号的密钥。";
    private const string CursorSdkPaidAccount = "需要付费套餐才能在 LiberCode 中使用 Grok Build。请升级此账号，或登录其他账号。";
    private const string CursorSdkCatalogFailed = "Cursor SDK 目录请求失败。详情请查看服务器日志。";
    private const string CursorSdkCatalogEmpty = "Cursor SDK 模型探测未返回任何内置模型。";
    private const string CursorSdkCatalogTimeout = "Cursor SDK 目录请求在 {0} 毫秒后超时。";

    internal sealed record CursorSdkProbeResult(ProviderHealth Health, IReadOnlyList<ModelDescriptor> Models,
        string? Detail = null, IReadOnlyList<string>? DetailValues = null);

    // Keep the localized diagnostic template and its values together across
    // the provider settings boundary; the settings view formats the label.
    internal static ProviderDetection ApplyCursorSdkProbeDiagnostic(ProviderDetection detection, CursorSdkProbeResult probe) =>
        detection with { Detail = probe.Detail, DetailValues = probe.DetailValues };

    private static async Task<(ProviderHealth, IReadOnlyList<ModelDescriptor>)> ReadCursorSdkStatusAsync(
        string key, ProviderConfiguration? configuration, CancellationToken ct)
    {
        var result = await ReadCursorSdkProbeAsync(key, false, configuration, ct);
        return (result.Health, result.Models);
    }

    private static async Task<CursorSdkProbeResult> ReadCursorSdkProbeAsync(
        string key, bool browser, ProviderConfiguration? configuration, CancellationToken ct)
    {
        using var handler = CreateCursorSdkScopedHttpHandler(configuration,
            Environment.GetEnvironmentVariable("no_proxy") ?? Environment.GetEnvironmentVariable("NO_PROXY"));
        using var scopedClient = handler is null ? null : new HttpClient(handler, disposeHandler: false);
        return await ReadCursorSdkProbeAsync(scopedClient ?? CursorHttp, key, browser, CursorSdkStatusRequestTimeout, ct);
    }

    internal static async Task<(ProviderHealth, IReadOnlyList<ModelDescriptor>)> ReadCursorSdkStatusAsync(
        HttpClient client, string key, TimeSpan requestTimeout, CancellationToken ct)
    {
        var result = await ReadCursorSdkProbeAsync(client, key, false, requestTimeout, ct);
        return (result.Health, result.Models);
    }

    internal static async Task<CursorSdkProbeResult> ReadCursorSdkProbeAsync(
        HttpClient client, string key, bool browser, TimeSpan requestTimeout, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(key)) return new(ProviderHealth.SignedOut, [], CursorSdkMissingKey);
        try
        {
            var account = await GetCursorAsync(client, "/v1/me", key, requestTimeout, ReadCursorCatalogResponseAsync, ct);
            if (account.Status != HttpStatusCode.Forbidden || account.PlanRequired)
            {
                // T3 allows /v1/me 403 only when metadata is blocked, not when the plan is too low.
                if (CursorSdkCatalogError(account, browser) is { } authError) return authError;
                if (Field(account.Body, "apiKeyName").ValueKind != JsonValueKind.String ||
                    Field(account.Body, "createdAt").ValueKind != JsonValueKind.String)
                    return new(ProviderHealth.Unverified, [], CursorSdkCatalogFailed);
            }
            var catalog = await GetCursorAsync(client, "/v1/models", key, requestTimeout, ReadCursorCatalogResponseAsync, ct);
            if (CursorSdkCatalogError(catalog, browser) is { } catalogError) return catalogError;
            if (Field(catalog.Body, "items") is not { ValueKind: JsonValueKind.Array } items)
                return new(ProviderHealth.Unverified, [], CursorSdkCatalogFailed);
            var models = new List<ModelDescriptor>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items.EnumerateArray())
            {
                // A schema violation is distinct from a healthy empty response.
                if (Field(item, "id").ValueKind != JsonValueKind.String || Field(item, "displayName").ValueKind != JsonValueKind.String)
                    return new(ProviderHealth.Unverified, [], CursorSdkCatalogFailed);
                var id = Text(item, "id").Trim();
                var name = Text(item, "displayName").Trim();
                if (id.Length == 0 || name.Length == 0 || !seen.Add(id)) continue;
                var aliases = StringArray(Field(item, "aliases"), value => value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "");
                models.Add(Model(ProviderDriverKind.Cursor, id, name) with { Aliases = aliases });
            }
            return new(ProviderHealth.Ready, models, models.Count == 0 ? CursorSdkCatalogEmpty : null);
        }
        catch (TimeoutException)
        {
            ct.ThrowIfCancellationRequested();
            return new(ProviderHealth.Unverified, [], CursorSdkCatalogTimeout,
                [((long)requestTimeout.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException)
        {
            ct.ThrowIfCancellationRequested();
            return new(ProviderHealth.Unverified, [], CursorSdkCatalogFailed);
        }
    }

    private sealed record CursorCatalogResponse(HttpStatusCode Status, JsonElement Body)
    {
        public bool PlanRequired => Text(Field(Body, "error"), "code") == "plan_required" || Text(Body, "code") == "plan_required";
    }

    private static async Task<CursorCatalogResponse> ReadCursorCatalogResponseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        JsonElement body = default;
        try
        {
            using var json = await ReadOpenCodeProbeJsonAsync(response, response.IsSuccessStatusCode ? 8 * 1024 * 1024 : 16 * 1024, ct);
            if (json is not null) body = json.RootElement.Clone();
        }
        catch (JsonException) when (!response.IsSuccessStatusCode) { /* HTTP status still conveys rejection. */ }
        return new(response.StatusCode, body);
    }

    private static CursorSdkProbeResult? CursorSdkCatalogError(CursorCatalogResponse response, bool browser) =>
        response.Status == HttpStatusCode.Unauthorized ? new(ProviderHealth.SignedOut, [], browser ? CursorSdkExpiredLogin : CursorSdkInvalidKey) :
        response.PlanRequired ? new(ProviderHealth.Unverified, [], browser ? CursorSdkPaidAccount : CursorSdkPaidKey) :
        (int)response.Status is < 200 or > 299 ? new(ProviderHealth.Unverified, [], CursorSdkCatalogFailed) : null;

    private static async Task<T> GetCursorAsync<T>(HttpClient client, string path, string key, TimeSpan requestTimeout,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(requestTimeout);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(CursorSdkApi, path));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                return await read(response, deadline.Token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                if (attempt != 0) throw new TimeoutException("Cursor SDK status request timed out.");
                // Retry this request only. Recreate and dispose its own request, response and deadline.
            }
        }
    }

    private static readonly TimeSpan CursorWorkerStartDeadline = TimeSpan.FromSeconds(45);

    private enum CursorWorkerFault { None, Timeout, Transport, Protocol, OutputLimit }

    internal static async IAsyncEnumerable<ProviderStreamEvent> ExecuteCursorSdkTurnAsync(ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct, CursorSdkWorkerPool? pool = null, TimeSpan? startupDeadline = null)
    {
        using var lifetime = pool is null ? null : CancellationTokenSource.CreateLinkedTokenSource(ct, pool.Lifetime);
        if (lifetime is not null) ct = lifetime.Token;
        if (request.IsDelegated || request.RuntimeMode is RuntimeMode.ApprovalRequired or RuntimeMode.AutoAcceptEdits)
        {
            yield return new(ProviderStreamEventKind.Error, "Cursor SDK 无法执行所选权限模式或受限委派。SDK 仅提供原生自动审核和沙箱设置。");
            yield break;
        }
        yield return new(ProviderStreamEventKind.PermissionNotice, "Cursor SDK 保留原生沙箱，会话内审批不可用。");
        var launch = request.Launch ?? throw new InvalidOperationException("Cursor SDK is not installed or signed in.");
        var state = request.SessionDirectory ?? throw new InvalidOperationException("Missing Cursor session directory.");
        Directory.CreateDirectory(state);
        var agentId = string.IsNullOrEmpty(request.ResumeSessionId) ? null : request.ResumeSessionId;
        var files = request.Attachments ?? [];
        var images = new List<CursorSdkImage>();
        foreach (var image in files.Where(file => file.IsImage))
            images.Add(new(Convert.ToBase64String(await File.ReadAllBytesAsync(image.FilePath, ct)), image.MimeType));
        var prompt = ProviderAttachmentInput.WithFilePaths(request.Prompt, files.Where(file => !file.IsImage));
        var input = new CursorSdkTurnInput(request.WorkingDirectory, Path.Combine(state, "store"), prompt,
            request.Selection.ModelId, request.RuntimeMode.ToString(), request.InteractionMode == InteractionMode.Plan ? "plan" : "agent", agentId, images, request.Orchestrator,
            request.Selection.InstanceId, request.ConversationOwnerId);
        ct.ThrowIfCancellationRequested();
        // A caller without a driver lifetime must never keep a warm process.
        var workerProtocol = launch.Remote is null && launch.Arguments.Count == 2 && launch.Arguments[1] == "worker";
        var turnId = workerProtocol ? Guid.NewGuid().ToString("N") : null;
        var rental = pool is null
            ? new CursorSdkWorkerPool.Rental(new RpcProcess(launch, [], ct, discardError: true), null, null, 0)
            : pool.TryRent(launch, request, input.StoreDirectory, workerProtocol, ct);
        if (rental is null)
        {
            yield return new(ProviderStreamEventKind.Error, "Cursor SDK 正在使用当前会话，请等待本轮结束。");
            yield break;
        }
        var rpc = rental.Process;
        ProviderStreamEvent? terminal = null;
        var idleAcknowledged = false;
        var started = !workerProtocol;
        string? establishedIdentity = null;
        var fault = CursorWorkerFault.None;
        using var startup = workerProtocol ? CancellationTokenSource.CreateLinkedTokenSource(ct) : null;
        try
        {
            var phase = ProviderOrchestrationEvents.IsSessionId(agentId) ? "resume" :
                rental.Reused ? "ready" : "starting";
            yield return new(ProviderStreamEventKind.StartupPhase, phase);
            var body = JsonSerializer.Serialize(input, CursorSdkJson.Default.CursorSdkTurnInput);
            startup?.CancelAfter(startupDeadline ?? CursorWorkerStartDeadline);
            fault = await SendCursorTurnAsync(rpc, turnId is null ? body :
                "{\"type\":\"turn\",\"id\":\"" + turnId + "\",\"request\":" + body + "}", startup?.Token ?? ct, ct);
            while (fault == CursorWorkerFault.None)
            {
                var (line, readFault) = await ReadCursorTurnAsync(rpc, workerProtocol, started ? ct : startup!.Token, ct);
                if (readFault != CursorWorkerFault.None) { fault = readFault; break; }
                if (line is null) break;
                var frame = Json(line);
                var type = Text(frame, "type");
                if (turnId is not null && (Text(frame, "turnId") != turnId ||
                    (!started && type is not ("agent" or "started" or "error")) ||
                    (started && type is ("agent" or "started"))))
                {
                    fault = CursorWorkerFault.Protocol;
                    break;
                }
                switch (type)
                {
                    case "started":
                        if (establishedIdentity is null) { fault = CursorWorkerFault.Protocol; break; }
                        started = true;
                        startup?.CancelAfter(Timeout.InfiniteTimeSpan);
                        if (phase != "ready") yield return new(ProviderStreamEventKind.StartupPhase, "ready");
                        // The worker's scoped started frame is emitted only after Agent.send
                        // resolves. Its earlier agent frame confirms ownership, not delivery.
                        if (turnId is not null)
                            yield return new(ProviderStreamEventKind.PromptAccepted, establishedIdentity, PromptReceiptId: turnId);
                        break;
                    case "agent":
                        var id = Text(frame, "id");
                        if (!ProviderOrchestrationEvents.IsSessionId(id) || establishedIdentity is not null ||
                            (agentId is not null && !string.Equals(agentId, id, StringComparison.Ordinal)))
                        {
                            fault = CursorWorkerFault.Protocol;
                            break;
                        }
                        establishedIdentity = id;
                        yield return new(ProviderStreamEventKind.SessionIdentity, id);
                        break;
                    case "text": yield return new(ProviderStreamEventKind.TextDelta, Text(frame, "text")); break;
                    case "reasoning": yield return new(ProviderStreamEventKind.ReasoningDelta, Text(frame, "text")); break;
                    case "tool-start": yield return new(ProviderStreamEventKind.ToolCallStarted, Text(frame, "name"), Text(frame, "name")); break;
                    case "tool-end": yield return new(ProviderStreamEventKind.ToolCallCompleted, Text(frame, "name"), Text(frame, "name")); break;
                    case "completed":
                        idleAcknowledged = Field(frame, "idle").ValueKind == JsonValueKind.True;
                        if (workerProtocol && !idleAcknowledged) { fault = CursorWorkerFault.Protocol; break; }
                        terminal = new(ProviderStreamEventKind.Completed, "");
                        break;
                    case "error":
                        var failureCode = Text(frame, "code");
                        terminal = new(ProviderStreamEventKind.Error, failureCode switch
                        {
                            "ownership-unverified" => "无法确认 Cursor SDK 会话属于当前凭据。未发送消息，也未新建替代会话。",
                            "resume-mismatch" => "Cursor SDK 未恢复原会话。未发送消息，也未新建替代会话。",
                            "authentication" => "Cursor SDK 需要重新登录。",
                            "permissions" => "Cursor SDK 无法用当前权限设置恢复此会话。",
                            "usage-limit" => "Cursor SDK 已达到用量限制。",
                            _ => "Cursor SDK 未能完成本轮会话。"
                        }, UsageLimit: failureCode == "usage-limit" ? new ProviderUsageLimit(null) : null);
                        break;
                    default:
                        if (workerProtocol) fault = CursorWorkerFault.Protocol;
                        break;
                }
                if (terminal is not null) break;
            }
        }
        finally
        {
            // Tokens used by the caller are already canceled when this is most needed.
            // Only a clean terminal enters the warm pool. Everything else retires this process.
            var returned = rental.Scope is not null && idleAcknowledged && !ct.IsCancellationRequested &&
                !rpc.HasExited && pool!.TryReturn(rental with { NativeId = establishedIdentity });
            if (!returned)
            {
                try { await FinishCursorSdkWorkerAsync(rpc, abort: terminal is null,
                    shutdown: workerProtocol && terminal is not null); }
                finally
                {
                    rpc.Dispose();
                    pool?.Release(rental);
                }
            }
        }
        ct.ThrowIfCancellationRequested();
        yield return terminal ?? new(ProviderStreamEventKind.Error, fault switch
        {
            CursorWorkerFault.Timeout => "Cursor SDK 启动本轮超时。为避免重复执行，没有自动重发。",
            CursorWorkerFault.OutputLimit => "Cursor SDK 返回的数据过大，已结束本轮。没有自动重发。",
            CursorWorkerFault.Protocol => "Cursor SDK 返回了无效的会话数据，已结束本轮。没有自动重发。",
            CursorWorkerFault.Transport => "Cursor SDK 连接已断开。为避免重复执行，没有自动重发。",
            _ => "Cursor SDK 在返回结果前退出。"
        });
    }

    private static async Task<CursorWorkerFault> SendCursorTurnAsync(RpcProcess rpc, string frame,
        CancellationToken phase, CancellationToken caller)
    {
        try { await rpc.SendAsync(frame, phase); return CursorWorkerFault.None; }
        catch (OperationCanceledException) when (!caller.IsCancellationRequested && phase.IsCancellationRequested)
        { return CursorWorkerFault.Timeout; }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        { caller.ThrowIfCancellationRequested(); return CursorWorkerFault.Transport; }
    }

    private static async ValueTask<(string? Line, CursorWorkerFault Fault)> ReadCursorTurnAsync(RpcProcess rpc, bool bounded,
        CancellationToken phase, CancellationToken caller)
    {
        try
        {
            var line = bounded ? await rpc.ReadBoundedLineAsync(phase) : await rpc.ReadLineAsync(phase);
            return (line, CursorWorkerFault.None);
        }
        catch (OperationCanceledException) when (!caller.IsCancellationRequested && phase.IsCancellationRequested)
        { return (null, CursorWorkerFault.Timeout); }
        catch (ProviderStartupOutputLimitException)
        { return (null, CursorWorkerFault.OutputLimit); }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        { caller.ThrowIfCancellationRequested(); return (null, CursorWorkerFault.Transport); }
    }

    private static async Task FinishCursorSdkWorkerAsync(RpcProcess rpc, bool abort, bool shutdown = false)
    {
        if (rpc.HasExited) return;
        using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        if (abort || shutdown)
        {
            try { await rpc.SendAsync(abort ? """{"type":"abort"}""" : """{"type":"shutdown"}""", grace.Token); }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException) { }
        }
        try { await rpc.WaitForExitAsync(grace.Token); }
        catch (OperationCanceledException) when (grace.IsCancellationRequested)
        {
            rpc.Stop();
            using var reap = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try { await rpc.WaitForExitAsync(reap.Token); }
            catch (OperationCanceledException) when (reap.IsCancellationRequested) { }
        }
    }

    public string CursorSessionDirectory(string threadId, string instanceId)
    {
        var key = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{threadId}\0{instanceId}"));
        return Path.Combine(dataDirectory, "cursor-sessions", Convert.ToHexString(key));
    }
}
