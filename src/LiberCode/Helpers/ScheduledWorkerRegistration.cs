using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LiberCode.Helpers;

public sealed class ScheduledWorkerRegistration
{
    internal const string Label = "dev.libercode.app.scheduled-worker";
    private const string MarkerValue = "libercode-scheduled-worker-v1\n";
    private const string MarkerSuffix = ".scheduled-worker-opt-in";

    private readonly string _database;
    private readonly LinuxScheduledWorkerRegistration? _linux;
    private readonly string? _executable;
    private readonly string _agentPath;
    private readonly string _guiDomain;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<int>> _launchctl;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ScheduledWorkerRegistration(string databasePath) : this(databasePath,
        InstalledExecutable(databasePath), UserHome, OperatingSystem.IsMacOS() ? GetEffectiveUserId() : 0, RunLaunchctlAsync,
        OperatingSystem.IsLinux() ? LinuxScheduledWorkerRegistration.ForCurrentUser(UserHome) : null) { }

    internal ScheduledWorkerRegistration(string databasePath, string? executable, string home, uint userId,
        Func<IReadOnlyList<string>, CancellationToken, Task<int>> launchctl)
        : this(databasePath, executable, home, userId, launchctl, null) { }

    internal ScheduledWorkerRegistration(string databasePath, string? executable, string home, uint userId,
        Func<IReadOnlyList<string>, CancellationToken, Task<int>> launchctl, LinuxScheduledWorkerRegistration? linux)
    {
        _linux = linux;
        _database = Path.GetFullPath(databasePath);
        _executable = executable;
        _agentPath = Path.Combine(home, "Library", "LaunchAgents", Label + ".plist");
        _guiDomain = "gui/" + userId.ToString(CultureInfo.InvariantCulture);
        _launchctl = launchctl;
    }

    private static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public bool IsSupported => _executable is not null;
    public bool IsEnabled => IsSupported && ReadOptIn(_database, _linux is not null) && (_linux?.IsRegistered ?? true);
    public bool CanDisable => IsSupported && (ReadOptIn(_database, _linux is not null) || (_linux?.HasUnits ?? File.Exists(_agentPath)));
    public bool UsesLinuxSystemd => IsSupported && _linux is not null;

    internal bool AllowsScheduledTask(LiberCode.Core.Automation.ScheduledTaskRecord? task) =>
        IsSupported && task is not null && (_linux is not null ? task.AllowLinuxBackground : task.AllowBackground);

    public static bool IsOptedIn(string databasePath) => OperatingSystem.IsMacOS() ? ReadOptIn(databasePath, false) :
        OperatingSystem.IsLinux() && ReadOptIn(databasePath, true) &&
        LinuxScheduledWorkerRegistration.ForCurrentUser(UserHome).IsRegistered;

    private static bool ReadOptIn(string databasePath, bool linux)
    {
        try
        {
            var path = Path.GetFullPath(databasePath) + (linux ? LinuxScheduledWorkerRegistration.MarkerSuffix : MarkerSuffix);
            var marker = new FileInfo(path);
            if (!marker.Exists || marker.LinkTarget is not null || marker.Length != MarkerValue.Length) return false;
            using var reader = File.OpenRead(path);
            Span<byte> contents = stackalloc byte[MarkerValue.Length];
            return reader.Length == contents.Length && reader.ReadAtLeast(contents, contents.Length, throwOnEndOfStream: false) == contents.Length &&
                reader.ReadByte() == -1 && Encoding.UTF8.GetString(contents) == MarkerValue;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return false; }
    }

    public async Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (_executable is not { } executable) throw new PlatformNotSupportedException();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var token = timeout.Token;
            var marker = _database + (_linux is null ? MarkerSuffix : LinuxScheduledWorkerRegistration.MarkerSuffix);
            // Always revoke worker admission before asking launchd to change registration.
            File.Delete(marker);
            if (_linux is { } linux)
            {
                await linux.ChangeAsync(enabled, token);
                if (enabled && linux.IsRegistered) WritePrivateFile(marker, MarkerValue);
                else if (enabled) throw new IOException("Cannot verify systemd worker units.");
                return;
            }
            if (!enabled)
            {
                if (await _launchctl(["bootout", _guiDomain + "/" + Label], token) != 0 &&
                    !IsAbsent(await _launchctl(["print", _guiDomain + "/" + Label], token)))
                    throw new IOException("Unable to verify LaunchAgent was unloaded.");
                File.Delete(_agentPath);
                return;
            }

            token.ThrowIfCancellationRequested();
            if (File.Exists(_agentPath) &&
                await _launchctl(["bootout", _guiDomain + "/" + Label], token) != 0 &&
                !IsAbsent(await _launchctl(["print", _guiDomain + "/" + Label], token)))
                throw new IOException("Unable to unload previous LaunchAgent.");

            Directory.CreateDirectory(Path.GetDirectoryName(_agentPath)!);
            WritePrivateFile(_agentPath, RenderPlist(executable));
            // Retain the plist on uncertainty so an explicit disable can retry cleanup.
            if (await _launchctl(["bootstrap", _guiDomain, _agentPath], token) != 0)
                throw new IOException("Unable to bootstrap LaunchAgent.");
            token.ThrowIfCancellationRequested();
            WritePrivateFile(marker, MarkerValue);
        }
        finally { _gate.Release(); }
    }

    private static bool IsAbsent(int status) => status is 3 or 113; // ESRCH / launchd's could-not-find-service

    internal static string RenderPlist(string executable)
    {
        if (!Path.IsPathFullyQualified(executable)) throw new ArgumentException("Expected an absolute bundle executable.", nameof(executable));
        var document = new XDocument(new XDeclaration("1.0", "UTF-8", null),
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"),
                new XElement("dict",
                    new XElement("key", "Label"), new XElement("string", Label),
                    new XElement("key", "ProgramArguments"), new XElement("array",
                        new XElement("string", executable), new XElement("string", "--scheduled-worker")),
                    new XElement("key", "StartInterval"), new XElement("integer", 60))));
        return document.Declaration + "\n" + document + "\n";
    }

    internal static void WritePrivateFile(string path, string content, bool overwrite = true)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var create = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) create.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var writer = new StreamWriter(new FileStream(temporary, create), new UTF8Encoding(false)))
                writer.Write(content);
            File.Move(temporary, path, overwrite);
        }
        finally { File.Delete(temporary); }
    }

    internal static bool IsInstalledForDatabase(string databasePath) => InstalledExecutable(databasePath) is not null;

    private static string? InstalledExecutable(string databasePath)
    {
        if (string.IsNullOrEmpty(UserHome) ||
            !string.Equals(Path.GetFullPath(databasePath), Path.Combine(UserHome, ".libercode", "libercode.db"), StringComparison.Ordinal) ||
            Environment.ProcessPath is not { } executable)
            return null;
        if (OperatingSystem.IsMacOS())
            return GetEffectiveUserId() != 0 && IsInstalledAppExecutable(executable, UserHome) ? executable : null;
        if (!OperatingSystem.IsLinux() || GetLinuxEffectiveUserId() == 0 ||
            executable != LinuxScheduledWorkerRegistration.InstalledExecutable || !File.Exists(executable) ||
            new FileInfo(executable).LinkTarget is not null || new DirectoryInfo("/opt").LinkTarget is not null ||
            new DirectoryInfo(Path.GetDirectoryName(executable)!).LinkTarget is not null ||
            !File.Exists("/usr/bin/systemctl")) return null;
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        return string.IsNullOrEmpty(config) || config == Path.Combine(UserHome, ".config") ? executable : null;
    }

    internal static bool IsInstalledAppExecutable(string executable, string home)
    {
        try
        {
            foreach (var parent in new[] { "/Applications", Path.Combine(home, "Applications") })
            {
                var app = Path.Combine(parent, "LiberCode.app");
                var contents = Path.Combine(app, "Contents");
                var macos = Path.Combine(contents, "MacOS");
                if (executable != Path.Combine(macos, "LiberCode") || !File.Exists(executable) ||
                    new FileInfo(executable).LinkTarget is not null ||
                    new DirectoryInfo(app).LinkTarget is not null ||
                    new DirectoryInfo(contents).LinkTarget is not null ||
                    new DirectoryInfo(macos).LinkTarget is not null)
                    continue;

                var configPath = Path.Combine(contents, "Info.plist");
                if (new FileInfo(configPath).LinkTarget is not null) continue;
                using var source = XmlReader.Create(configPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore,
                    XmlResolver = null, MaxCharactersInDocument = 131_072 });
                var dict = XDocument.Load(source).Root?.Element("dict");
                if (dict is null) continue;
                string? Property(string key) => dict.Elements("key").FirstOrDefault(element => element.Value == key)
                    ?.ElementsAfterSelf().FirstOrDefault() is { Name.LocalName: "string" } property ? property.Value : null;
                if (Property("CFBundleIdentifier") == "dev.libercode.app" && Property("CFBundleExecutable") == "LiberCode")
                    return true;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or ArgumentException)
        { }
        return false;
    }

    private static Task<int> RunLaunchctlAsync(IReadOnlyList<string> arguments, CancellationToken token) =>
        RunRegistrationProcessAsync("/bin/launchctl", arguments, token);

    internal static Task<int> RunSystemctlAsync(IReadOnlyList<string> arguments, CancellationToken token) =>
        RunRegistrationProcessAsync("/usr/bin/systemctl", ["--user", "--no-pager", .. arguments], token);

    internal static async Task<bool> SystemdUnitMatchesAsync(string name, string expected, CancellationToken token)
    {
        var start = new ProcessStartInfo("/usr/bin/systemctl")
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "--user", "--no-pager", "show", "--all", "--property=FragmentPath", "--property=DropInPaths", name })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Unable to inspect systemd worker.");
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        try
        {
            var response = new char[8193];
            var length = await process.StandardOutput.ReadBlockAsync(response.AsMemory(), token);
            if (length >= response.Length) { Stop(process); return false; }
            await process.WaitForExitAsync(token);
            await stderr;
            if (process.ExitCode != 0) return false;
            var lines = new string(response, 0, length).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return lines.Length == 2 && lines.Contains("FragmentPath=" + expected, StringComparer.Ordinal) &&
                lines.Contains("DropInPaths=", StringComparer.Ordinal);
        }
        catch (OperationCanceledException) { Stop(process); throw; }
    }

    private static void Stop(Process process)
    {
        try { process.Kill(); }
        catch (InvalidOperationException) { }
    }

    private static async Task<int> RunRegistrationProcessAsync(string executable, IReadOnlyList<string> arguments, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Unable to start worker registration tool.");
        var drainOutput = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token);
        var drainError = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        try
        {
            await process.WaitForExitAsync(token);
            await Task.WhenAll(drainOutput, drainError);
        }
        catch (OperationCanceledException)
        {
            Stop(process);
            try { await Task.WhenAll(drainOutput, drainError); }
            catch (OperationCanceledException) { }
            throw;
        }
        return process.ExitCode;
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetLinuxEffectiveUserId();

    [DllImport("libSystem.B.dylib", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
}
