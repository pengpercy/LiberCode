using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Core.Terminal;

public enum ControlledSshPtyFailure { Unverified, Timeout, DirectoryUnavailable, PseudoterminalRefused, ConnectionFailed }

public sealed class ControlledSshPtyException(ControlledSshPtyFailure failure)
    : IOException("OpenSSH did not confirm an interactive remote PTY.")
{
    public ControlledSshPtyFailure Failure { get; } = failure;
}

/// <summary>A registered project terminal request. This never downgrades to redirected SSH.</summary>
public sealed class ControlledSshPtyPlan
{
    internal static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(12);
    private readonly string _executable;
    private readonly string _localDirectory;

    public string Host { get; }
    public string Directory { get; }

    private ControlledSshPtyPlan(string executable, string localDirectory, string host, string directory) =>
        (_executable, _localDirectory, Host, Directory) = (executable, localDirectory, host, directory);

    public static ControlledSshPtyPlan? Prepare(string executable, string localDirectory, string host,
        string directory, bool registered)
    {
        if (!registered || !ValidHost(host) || string.IsNullOrEmpty(directory) ||
            directory[0] != '/' || directory.Length > 4096 || directory.Any(char.IsControl) ||
            directory.Split('/').Any(part => part is "." or "..") ||
            !Path.IsPathFullyQualified(executable) || !File.Exists(executable) ||
            !Path.IsPathFullyQualified(localDirectory) || !System.IO.Directory.Exists(localDirectory))
            return null;
        return new(executable, localDirectory, host, directory);
    }

    private static bool ValidHost(string host)
    {
        var parts = host.Split('@');
        return parts.Length is 1 or 2 && SafePart(parts[^1], 253, firstMayBeUnderscore: false) &&
            (parts.Length == 1 || SafePart(parts[0], 64, firstMayBeUnderscore: true));

        static bool SafePart(string part, int limit, bool firstMayBeUnderscore) =>
            part.Length is > 0 && part.Length <= limit &&
            (char.IsAsciiLetterOrDigit(part[0]) || firstMayBeUnderscore && part[0] == '_') &&
            part.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_');
    }

    internal (ProcessStartInfo Start, byte[] Marker) CreateStartInfo()
    {
        var challenge = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        // Use printable ASCII: Windows ConPTY's VT layer can translate or
        // discard C0 control separators before OpenSSH output reaches us.
        var markerText = "LC-PTY-" + challenge + "-END";
        var marker = Encoding.ASCII.GetBytes(markerText);
        var start = new ProcessStartInfo(_executable) { WorkingDirectory = _localDirectory };
        start.Environment["TERM"] = "xterm-256color";
        foreach (var argument in new[]
        {
            "-tt", "-e", "none",
            "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes",
            "-o", "ConnectTimeout=8", "-o", "ConnectionAttempts=1",
            "-o", "ForwardAgent=no", "-o", "ForwardX11=no", "-o", "ClearAllForwardings=yes",
            "-o", "PermitLocalCommand=no", "-o", "ControlMaster=no", "-o", "ControlPath=none",
            "-o", "RemoteCommand=none", "--", Host
        }) start.ArgumentList.Add(argument);
        // OpenSSH transmits a remote command string. Quote the exact registered
        // checkout name as a POSIX token; neither user input nor config becomes a command.
        var command = "cd " + ShellQuote(Directory) +
            " || exit 73; test -t 0 && test -t 1 && test -t 2 || exit 74; " +
            "printf '" + markerText + "'; exec /bin/sh -i";
        start.ArgumentList.Add("/bin/sh -c " + ShellQuote(command));
        return (start, marker);
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    internal async Task<(ITerminalPtyTransport Transport, byte[] Remaining)> ConnectAsync(
        Func<ProcessStartInfo, ITerminalPtyTransport> start, CancellationToken token, TimeSpan? timeout = null)
    {
        token.ThrowIfCancellationRequested();
        var startup = CreateStartInfo();
        var transport = start(startup.Start);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout ?? HandshakeTimeout);
        try
        {
            var bytes = new byte[65_536];
            var length = 0;
            while (length < bytes.Length)
            {
                int read = await transport.Output.ReadAsync(bytes.AsMemory(length, Math.Min(4096, bytes.Length - length)),
                    deadline.Token).AsTask().WaitAsync(deadline.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    int? exit = null;
                    try { exit = await transport.Completion.WaitAsync(TimeSpan.FromMilliseconds(200), deadline.Token).ConfigureAwait(false); }
                    catch (TimeoutException) { }
                    throw new ControlledSshPtyException(exit switch
                    {
                        73 => ControlledSshPtyFailure.DirectoryUnavailable,
                        74 => ControlledSshPtyFailure.PseudoterminalRefused,
                        255 => ControlledSshPtyFailure.ConnectionFailed,
                        _ => ControlledSshPtyFailure.Unverified
                    });
                }
                length += read;
                var offset = bytes.AsSpan(0, length).IndexOf(startup.Marker);
                if (offset >= 0)
                    return (transport, bytes.AsSpan(offset + startup.Marker.Length,
                        length - offset - startup.Marker.Length).ToArray());
            }
            throw new ControlledSshPtyException(ControlledSshPtyFailure.Unverified);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
        {
            transport.Dispose();
            throw new ControlledSshPtyException(ControlledSshPtyFailure.Timeout);
        }
        catch
        {
            transport.Dispose();
            throw;
        }
    }
}
