using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using LiberCode.Contracts;

namespace LiberCode.Providers;

/// <summary>
/// Print-mode CLI transport for providers with no connected approval protocol.
/// </summary>
public sealed class GenericCliStreamingDriver : IStreamingProviderDriver, IDisposable
{
    private readonly string _executable;
    private readonly Func<ProviderTurnRequest, IReadOnlyList<string>> _argBuilder;
    private readonly ProviderSetup.CursorSdkWorkerPool? _cursorWorkerPool;
    private readonly MuseTurnOwners? _museTurnOwners;

    public ProviderDriverKind Kind { get; }
    public string DisplayName { get; }

    public GenericCliStreamingDriver(
        ProviderDriverKind kind,
        string displayName,
        string executable,
        Func<ProviderTurnRequest, IReadOnlyList<string>> argBuilder)
    {
        Kind = kind;
        DisplayName = displayName;
        _executable = executable;
        _argBuilder = argBuilder;
        if (kind == ProviderDriverKind.Cursor) _cursorWorkerPool = new();
        if (kind == ProviderDriverKind.Muse) _museTurnOwners = new();
    }

    public void Dispose() => _cursorWorkerPool?.Dispose();

    public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(BuiltInProviderCatalog.GetDefaultInstances().First(p => p.Driver == Kind));

    public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(
        ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (Kind == ProviderDriverKind.Cursor && request.Configuration?.LoginMethod == "sdk")
        {
            if (request.Launch?.Remote is not null || request.Configuration.RemoteHost.Length > 0)
            {
                yield return new(ProviderStreamEventKind.Error, "Cursor SDK 只支持本地会话，SSH 连接需要单独配置 Cursor CLI。");
                yield break;
            }
            await foreach (var item in ProviderSetup.ExecuteCursorSdkTurnAsync(request, cancellationToken, _cursorWorkerPool))
                yield return item;
            yield break;
        }
        if (Kind == ProviderDriverKind.Pi)
        {
            await foreach (var item in ProviderSetup.ExecutePiTurnAsync(request, cancellationToken)) yield return item;
            yield break;
        }
        if (Kind == ProviderDriverKind.Muse)
        {
            await foreach (var item in ProviderSetup.ExecuteMuseTurnAsync(request, cancellationToken, _museTurnOwners!)) yield return item;
            yield break;
        }
        if (request.IsDelegated || request.InteractionMode == InteractionMode.Plan || request.RuntimeMode != RuntimeMode.FullAccess)
        {
            yield return new(ProviderStreamEventKind.Error, $"{DisplayName} CLI 无法执行所选权限模式。此通道只支持显式完全访问的普通会话，由提供方管理权限。");
            yield break;
        }
        yield return new(ProviderStreamEventKind.PermissionNotice, $"{DisplayName} CLI 的工具权限由提供方管理，会话内审批不可用。");
        if (request.Attachments is { Count: > 0 } files)
            request = request with { Prompt = ProviderAttachmentInput.WithFilePaths(request.Prompt, files) };
        var psi = new ProcessStartInfo(request.Launch?.Executable ?? _executable)
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        request.Launch?.Apply(psi);
        foreach (var arg in _argBuilder(request))
            psi.ArgumentList.Add(arg);

        Process? proc = null;
        string? startError = null;
        try
        {
            proc = Process.Start(ProviderSetup.WrapRemote(psi, request.Launch));
        }
        catch (Exception ex)
        {
            startError = $"无法启动 `{_executable}` CLI：{ex.Message}";
        }

        if (startError is not null || proc is null)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, startError ?? $"无法启动 `{_executable}` CLI。");
            yield break;
        }

        using (proc)
        {
            using var stop = cancellationToken.Register(() => ProviderProcess.Stop(proc));
            var stderr = proc.StandardError.ReadToEndAsync(cancellationToken);
            while (await proc.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                    yield return new ProviderStreamEvent(ProviderStreamEventKind.TextDelta, line + "\n");
            }

            await proc.WaitForExitAsync(cancellationToken);
            await stderr;
            yield return proc.ExitCode == 0
                ? new ProviderStreamEvent(ProviderStreamEventKind.Completed, string.Empty)
                : new ProviderStreamEvent(ProviderStreamEventKind.Error, $"CLI 退出码 {proc.ExitCode}。");
        }
    }
}
