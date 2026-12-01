using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using LiberCode.Contracts;

namespace LiberCode.Providers;

/// <summary>
/// Generic CLI streaming driver for providers that emit line-delimited stdout text/JSON
/// (Cursor, OpenCode, Grok, Kiro, Fx, Pi, Muse). 100% NativeAOT zero-reflection.
/// </summary>
public sealed class GenericCliStreamingDriver : IStreamingProviderDriver
{
    private readonly string _executable;
    private readonly Func<ProviderTurnRequest, IReadOnlyList<string>> _argBuilder;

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
    }

    public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(BuiltInProviderCatalog.GetDefaultInstances().First(p => p.Driver == Kind));

    public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(
        ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (Kind == ProviderDriverKind.Cursor && request.Configuration?.LoginMethod == "sdk")
        {
            await foreach (var item in ProviderSetup.ExecuteCursorSdkTurnAsync(request, cancellationToken))
                yield return item;
            yield break;
        }
        if (Kind is not (ProviderDriverKind.Pi or ProviderDriverKind.OpenCode) && request.Attachments is { Count: > 0 } files)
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
