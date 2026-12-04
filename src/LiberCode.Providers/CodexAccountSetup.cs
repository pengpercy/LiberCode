using System.Collections.Concurrent;
using System.Text.Json;
using LiberCode.Contracts;

namespace LiberCode.Providers;

public sealed partial class ProviderSetup
{
    private static readonly SemaphoreSlim CodexLoginGate = new(1);

    private static readonly ConcurrentDictionary<string, (long Epoch, int Busy)> CodexAuthEpochs = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    internal static long? CodexManagedAuthEpoch(string? home)
    {
        if (home is null || !CodexAuthEpochs.TryGetValue(home, out var state)) return 0;
        return state.Busy == 0 ? state.Epoch : null;
    }

    private void ChangeCodexManagedAuthEpoch(ProviderLaunch launch, bool begin)
    {
        if (launch.Environment.TryGetValue("CODEX_HOME", out var home))
            CodexAuthEpochs.AddOrUpdate(home, (1, begin ? 1 : 0),
                (_, state) => (state.Epoch + 1, begin ? state.Busy + 1 : Math.Max(0, state.Busy - 1)));
        InvalidateCodexSkillsAppServer();
    }


    public async Task<bool> LoginCodexAccountAsync(ProviderInstanceInfo instance, Action<Uri> authorize, CancellationToken cancellationToken)
    {
        if (instance.Driver != ProviderDriverKind.Codex || instance.Configuration?.LoginMethod != "managed")
            throw new ArgumentException("Expected a managed local Codex instance.", nameof(instance));
        var launch = CreateLaunch(instance, "", forTurn: false) ?? throw new InvalidOperationException("Codex CLI is not installed.");
        if (launch.Remote is not null) throw new InvalidOperationException("Use remote Codex login on the SSH device.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        await CodexLoginGate.WaitAsync(ct);
        ChangeCodexManagedAuthEpoch(launch, begin: true);
        try
        {
            using var rpc = new RpcProcess(launch, ["app-server"], ct);
            if (!await InitializeCodexAsync(rpc, ct)) return false;
            var response = await rpc.RequestAsync("\"method\":\"account/login/start\",\"params\":{\"type\":\"chatgpt\"}", false, ct);
            var result = Field(response, "result");
            var loginId = Text(result, "loginId");
            var url = Text(result, "authUrl");
            if (loginId.Length == 0 || !Uri.TryCreate(url, UriKind.Absolute, out var authUri) || authUri.Scheme != Uri.UriSchemeHttps
                || authUri.UserInfo.Length != 0 || authUri.Host is not ("auth.openai.com" or "chatgpt.com")) return false;
            authorize(authUri);
            while (await rpc.ReadLineAsync(ct) is { } line)
            {
                var frame = Json(line);
                if (Text(frame, "method") != "account/login/completed") continue;
                var login = Field(frame, "params");
                if (Text(login, "loginId") != loginId) continue;
                if (Field(login, "success").ValueKind != JsonValueKind.True) return false;
                var status = Field(await rpc.RequestAsync("\"method\":\"account/read\",\"params\":{}", false, ct), "result");
                return Field(status, "account").ValueKind == JsonValueKind.Object;
            }
            return false;
        }
        finally
        {
            ChangeCodexManagedAuthEpoch(launch, begin: false);
            CodexLoginGate.Release();
        }
    }

    public async Task<bool> LogoutCodexAccountAsync(ProviderInstanceInfo instance, CancellationToken ct)
    {
        if (instance.Driver != ProviderDriverKind.Codex || instance.Configuration?.LoginMethod != "managed"
            || CreateLaunch(instance, "", forTurn: false) is not { Remote: null } launch) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        ChangeCodexManagedAuthEpoch(launch, begin: true);
        try
        {
            using var rpc = new RpcProcess(launch, ["app-server"], timeout.Token);
            if (!await InitializeCodexAsync(rpc, timeout.Token)) return false;
            var response = await rpc.RequestAsync("\"method\":\"account/logout\",\"params\":{}", false, timeout.Token);
            return Field(response, "error").ValueKind == JsonValueKind.Undefined && Field(response, "result").ValueKind == JsonValueKind.Object;
        }
        finally { ChangeCodexManagedAuthEpoch(launch, begin: false); }
    }

    private static async Task<bool> InitializeCodexAsync(RpcProcess rpc, CancellationToken ct)
    {
        var initialized = await rpc.RequestAsync("\"method\":\"initialize\",\"params\":" + CodexAppServerStartup.InitializeParams, false, ct);
        if (Field(initialized, "result").ValueKind != JsonValueKind.Object) return false;
        await rpc.SendAsync("{\"method\":\"initialized\"}", ct);
        return true;
    }

    private string CodexAccountPath(ProviderInstanceInfo instance)
    {
        var name = OwnedCredentialId(instance);
        var isolated = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)));
        var path = Path.Combine(dataDirectory, "codex-accounts", isolated);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    public static string OwnedCredentialId(ProviderInstanceInfo instance) => instance.Configuration?.CredentialProfileId is { Length: > 0 } id
        ? id : instance.InstanceId;
}
