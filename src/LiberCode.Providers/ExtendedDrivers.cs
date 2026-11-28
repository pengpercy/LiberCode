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
        var psi = new ProcessStartInfo(_executable)
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in _argBuilder(request))
            psi.ArgumentList.Add(arg);

        Process? proc = null;
        string? startError = null;
        try
        {
            proc = Process.Start(psi);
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
            while (await proc.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                    yield return new ProviderStreamEvent(ProviderStreamEventKind.TextDelta, line + "\n");
            }

            await proc.WaitForExitAsync(cancellationToken);
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Completed, string.Empty);
        }
    }
}
