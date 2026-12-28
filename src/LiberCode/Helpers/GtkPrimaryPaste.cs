using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;

namespace LiberCode.Helpers;

/// <summary>The Linux desktop's primary-selection paste preference, not the ordinary clipboard.</summary>
internal static class GtkPrimaryPaste
{
    private static readonly string[] GsettingsArguments = ["get", "org.gnome.desktop.interface", "gtk-enable-primary-paste"];
    private static readonly string[] DconfArguments = ["read", "/org/gnome/desktop/interface/gtk-enable-primary-paste"];
    private const int MaximumOutput = 128;

    internal static bool ReadEnabled() => !OperatingSystem.IsLinux() ||
        ReadEnabledAsync(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"), RunSystemUtilityAsync)
            .GetAwaiter().GetResult();

    internal static async Task<bool> ReadEnabledAsync(string? desktop,
        Func<string, string[], CancellationToken, Task<string?>> read)
    {
        // A missing schema, missing utility or unresponsive session must not
        // disable ordinary desktop behavior. Only the exact explicit false
        // from the selected preference reader disables primary paste.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        string? output;
        if (desktop?.Split(':').Contains("GNOME", StringComparer.Ordinal) == true)
            output = await TryRead("gsettings", GsettingsArguments).ConfigureAwait(false);
        else
        {
            output = await TryRead("dconf", DconfArguments).ConfigureAwait(false);
            // Empty dconf output is a successful, unset preference; only a
            // failed reader falls back to the effective gsettings value.
            if (output is null && !deadline.IsCancellationRequested)
                output = await TryRead("gsettings", GsettingsArguments).ConfigureAwait(false);
        }
        return output?.Trim() != "false";

        async Task<string?> TryRead(string command, string[] arguments)
        {
            try { return await read(command, arguments.ToArray(), deadline.Token)
                .WaitAsync(deadline.Token).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                Win32Exception or InvalidOperationException or InvalidDataException or OperationCanceledException)
            { return null; }
        }
    }

    // No shell or user PATH lookup. These fixed system preference readers
    // are read-only; a different installation location simply stays enabled.
    private static async Task<string?> RunSystemUtilityAsync(string command, string[] arguments,
        CancellationToken token)
    {
        var executable = command switch
        {
            "gsettings" => "/usr/bin/gsettings",
            "dconf" => "/usr/bin/dconf",
            _ => null
        };
        if (executable is null || !File.Exists(executable) || token.IsCancellationRequested) return null;
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = "/", UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        ConfigureReaderEnvironment(start.Environment);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        var started = false;
        try
        {
            if (!process.Start()) return null;
            started = true;
            process.StandardInput.Close();
            var stdout = ReadSmallAsync(process.StandardOutput, token);
            var stderr = ReadSmallAsync(process.StandardError, token);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(token)).ConfigureAwait(false);
            return process.ExitCode == 0 ? await stdout.ConfigureAwait(false) : null;
        }
        finally
        {
            if (started)
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
        }
    }

    // Fixed trusted utility and loader paths, but preserve the actual local
    // preference/session addresses needed to read the user's desktop setting.
    // AppImage, plugin, schema, dynamic loader and shell override variables
    // cannot redirect this narrowly scoped reader.
    internal static void ConfigureReaderEnvironment(IDictionary<string, string?> environment)
    {
        string[] keep = ["HOME", "USER", "LOGNAME", "XDG_CONFIG_HOME", "XDG_RUNTIME_DIR",
            "DBUS_SESSION_BUS_ADDRESS", "LANG", "LC_ALL", "LC_CTYPE", "DCONF_PROFILE"];
        foreach (var key in environment.Keys.ToArray())
            if (!keep.Contains(key, StringComparer.Ordinal)) environment.Remove(key);
        environment["PATH"] = "/usr/bin:/bin";
        environment["XDG_DATA_DIRS"] = "/usr/local/share:/usr/share";
        environment["XDG_CONFIG_DIRS"] = "/etc/xdg";
    }

    private static async Task<string> ReadSmallAsync(StreamReader reader, CancellationToken token)
    {
        var chars = new char[MaximumOutput + 1];
        var count = 0;
        while (count < chars.Length)
        {
            var read = await reader.ReadAsync(chars.AsMemory(count), token).ConfigureAwait(false);
            if (read == 0) return new string(chars, 0, count);
            count += read;
        }
        throw new InvalidDataException("GTK preference output exceeded its bound.");
    }

    // Avalonia's paste event identifies the clipboard used by the actual
    // TextBox. Do not cancel ordinary clipboard paste, terminal input, tab
    // middle-click, missing/aliased clipboards or unrelated routed events.
    internal static void AttachDisabledGuard(Func<TopLevel, IClipboard?>? primaryResolver = null)
    {
        var resolvePrimary = primaryResolver ?? (static top => top.TryGetClipboard(ClipboardType.PrimarySelection));
        TextBox.PastingFromClipboardEvent.AddClassHandler<TextBox>((box, args) =>
        {
            if (args is not PastingFromClipboardEventArgs { Clipboard: { } clipboard } ||
                !ReferenceEquals(args.Source, box) || TopLevel.GetTopLevel(box) is not { } owner ||
                resolvePrimary(owner) is not { } primary || ReferenceEquals(primary, owner.Clipboard) ||
                !ReferenceEquals(primary, clipboard)) return;
            args.Handled = true;
        });
    }
}
