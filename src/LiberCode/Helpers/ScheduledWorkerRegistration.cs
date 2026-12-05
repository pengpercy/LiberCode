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
    private readonly string? _executable;
    private readonly string _agentPath;
    private readonly string _guiDomain;
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<int>> _launchctl;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ScheduledWorkerRegistration(string databasePath) : this(databasePath,
        InstalledExecutable(databasePath), UserHome, OperatingSystem.IsMacOS() ? GetEffectiveUserId() : 0, RunLaunchctlAsync) { }

    internal ScheduledWorkerRegistration(string databasePath, string? executable, string home, uint userId,
        Func<IReadOnlyList<string>, CancellationToken, Task<int>> launchctl)
    {
        _database = Path.GetFullPath(databasePath);
        _executable = executable;
        _agentPath = Path.Combine(home, "Library", "LaunchAgents", Label + ".plist");
        _guiDomain = "gui/" + userId.ToString(CultureInfo.InvariantCulture);
        _launchctl = launchctl;
    }

    private static string UserHome => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public bool IsSupported => _executable is not null;
    public bool IsEnabled => IsSupported && IsOptedIn(_database);
    public bool CanDisable => IsSupported && (IsEnabled || File.Exists(_agentPath));

    public static bool IsOptedIn(string databasePath)
    {
        try
        {
            var path = Path.GetFullPath(databasePath) + MarkerSuffix;
            var marker = new FileInfo(path);
            if (!marker.Exists || marker.LinkTarget is not null) return false;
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
            var marker = _database + MarkerSuffix;
            // Always revoke worker admission before asking launchd to change registration.
            File.Delete(marker);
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

    private static void WritePrivateFile(string path, string content)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var create = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) create.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var writer = new StreamWriter(new FileStream(temporary, create), new UTF8Encoding(false)))
                writer.Write(content);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    internal static bool IsInstalledForDatabase(string databasePath) => InstalledExecutable(databasePath) is not null;

    private static string? InstalledExecutable(string databasePath)
    {
        if (!OperatingSystem.IsMacOS() || GetEffectiveUserId() == 0 || string.IsNullOrEmpty(UserHome) ||
            !string.Equals(Path.GetFullPath(databasePath), Path.Combine(UserHome, ".libercode", "libercode.db"), StringComparison.Ordinal) ||
            Environment.ProcessPath is not { } executable)
            return null;
        return IsInstalledAppExecutable(executable, UserHome) ? executable : null;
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

    private static async Task<int> RunLaunchctlAsync(IReadOnlyList<string> arguments, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("/bin/launchctl")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Unable to start launchctl.");
        var drainOutput = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token);
        var drainError = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        try
        {
            await process.WaitForExitAsync(token);
            await Task.WhenAll(drainOutput, drainError);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { }
            try { await Task.WhenAll(drainOutput, drainError); }
            catch (OperationCanceledException) { }
            throw;
        }
        return process.ExitCode;
    }

    [DllImport("libSystem.B.dylib", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
}
