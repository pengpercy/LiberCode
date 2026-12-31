using System.Diagnostics;
using System.Globalization;
using System.Text;
using LiberCode.Core.Diagnostics;

namespace LiberCode.Core.Projects;

public delegate Task<(int ExitCode, string StdOut, string StdErr)> ProjectCommand(
    string directory, string executable, IReadOnlyList<string> arguments, string? input,
    IReadOnlyDictionary<string, string>? environment, CancellationToken token);

public sealed record ProjectEntry(bool IsDirectory, bool IsFile, string? Link)
{
    public bool Exists => IsDirectory || IsFile || Link is not null;
}

public sealed class ProjectMachine(string? host = null, ProjectCommand? command = null)
{
    public static ProjectMachine Local { get; } = new();
    public string? Host { get; } = host;
    public bool IsRemote => Host is not null;
    public StringComparer PathComparer => IsRemote ? StringComparer.Ordinal : ProjectWorkspace.PathComparer;
    public bool IsAbsolute(string path) => IsRemote ? path.StartsWith('/') : Path.IsPathFullyQualified(path);
    public string Name(string path) => IsRemote ? path[(path.LastIndexOf('/') + 1)..] : Path.GetFileName(path);
    public string? Parent(string path) => !IsRemote ? Path.GetDirectoryName(path)
        : path == "/" ? null : path[..Math.Max(1, path.LastIndexOf('/'))];

    public string Resolve(string path, string root)
    {
        if (!IsRemote) return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, root));
        if (path.Contains('\0') || !root.StartsWith('/')) throw new ArgumentException("Invalid remote path.");
        var parts = new List<string>();
        foreach (var part in (path.StartsWith('/') ? path : root + "/" + path).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            }
            else if (part != ".") parts.Add(part);
        }
        return "/" + string.Join('/', parts);
    }

    public bool Contains(string root, string path) => IsRemote
        ? root == "/" && path.StartsWith('/') || path == root || path.StartsWith(root + "/", StringComparison.Ordinal)
        : ProjectWorkspace.ContainsFolder(root, path);

    public string Relative(string root, string path)
    {
        if (!IsRemote) return Path.GetRelativePath(root, path);
        var a = root.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var b = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var same = 0;
        while (same < a.Length && same < b.Length && a[same] == b[same]) same++;
        return same == a.Length && same == b.Length ? "." :
            string.Join('/', Enumerable.Repeat("..", a.Length - same).Concat(b.Skip(same)));
    }

    public bool SamePath(string first, string second)
    {
        if (!IsRemote) return Git.WorktreeManager.PathsMatch(first, second);
        return first == second;
    }

    public Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(string directory, string executable,
        IReadOnlyList<string> args, CancellationToken token, string? input = null, IReadOnlyDictionary<string, string>? environment = null) =>
        (command ?? RunLocalAsync)(directory, executable, args, input, environment, token);

    internal bool SupportsLosslessLocalOutput => !IsRemote && command is null;

    // Latin-1 carries each byte unchanged. Only callers that own their wire
    // framing use this; ordinary stdout and all stderr remain UTF-8.
    internal Task<(int ExitCode, string StdOut, string StdErr)> RunLosslessLocalOutputAsync(
        string directory, string executable, IReadOnlyList<string> args, CancellationToken token,
        IReadOnlyDictionary<string, string>? environment = null, int? maximumOutputBytes = null)
    {
        if (!SupportsLosslessLocalOutput) return RunAsync(directory, executable, args, token, environment: environment);
        var start = BuildLocalStartInfo(directory, executable, args, environment, OperatingSystem.IsWindows());
        return RunProcessAsync(start, null, token, Encoding.Latin1, maximumOutputBytes);
    }

    // Scoped local machine output must fail as a whole if either pipe exceeds its byte budget.
    // The injected command is used by the in-process adapter seam, never as a remote fallback.
    internal async Task<(int ExitCode, string StdOut, string StdErr)> RunBoundedLocalUtf8Async(
        string directory, string executable, IReadOnlyList<string> args, int stdoutLimit, int stderrLimit,
        CancellationToken token, IReadOnlyDictionary<string, string>? environment = null)
    {
        token.ThrowIfCancellationRequested();
        if (IsRemote || stdoutLimit <= 0 || stderrLimit <= 0)
            throw new InvalidOperationException("A local process and positive output limits are required.");
        var utf8 = new UTF8Encoding(false, true);
        if (command is not null)
        {
            var captured = await command(directory, executable, args, null, environment, token);
            token.ThrowIfCancellationRequested();
            if (utf8.GetByteCount(captured.StdOut) > stdoutLimit || utf8.GetByteCount(captured.StdErr) > stderrLimit)
                throw new InvalidDataException("Bounded process output exceeded its limit.");
            return captured;
        }
        var start = BuildLocalStartInfo(directory, executable, args, environment, OperatingSystem.IsWindows());
        return await RunProcessAsync(start, null, token, utf8, stdoutLimit, boundedUtf8ErrorBytes: stderrLimit);
    }

    public async Task<string> HomeAsync(CancellationToken token)
    {
        if (!IsRemote) return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var output = await ShellAsync("pwd -P", [], token);
        return Resolve(output.TrimEnd('\r', '\n'), "/");
    }

    public async Task<ProjectEntry> EntryAsync(string path, CancellationToken token)
    {
        if (!IsRemote)
        {
            var file = new FileInfo(path);
            return new(Directory.Exists(path), file.Exists, file.LinkTarget);
        }
        var output = await ShellAsync("""
            if [ -L "$1" ]; then printf 'l\000'; readlink "$1"
            elif [ -d "$1" ]; then printf 'd'
            elif [ -f "$1" ]; then printf 'f'
            fi
            """, [path], token);
        return new(output == "d", output == "f", output.StartsWith("l\0", StringComparison.Ordinal) ? output[2..].TrimEnd('\n') : null);
    }

    public async Task<bool> DirectoryExistsAsync(string path, CancellationToken token) =>
        IsRemote ? (await EntryAsync(path, token)).IsDirectory : Directory.Exists(path);

    public async Task<IReadOnlyList<string>> EntriesAsync(string path, CancellationToken token)
    {
        if (!IsRemote) return Directory.EnumerateFileSystemEntries(path).ToArray();
        var output = await ShellAsync("""
            for entry in "$1"/* "$1"/.[!.]* "$1"/..?*; do
                if [ -e "$entry" ] || [ -L "$entry" ]; then printf '%s\000' "$entry"; fi
            done
            """, [path], token);
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    public async Task<string?> ReadTextAsync(string path, int maxSize, CancellationToken token)
    {
        if (!IsRemote)
        {
            if (!File.Exists(path)) return null;
            if (new FileInfo(path).Length > maxSize) throw new IOException("The project file is too large.");
            return await File.ReadAllTextAsync(path, token);
        }
        var output = await ShellAsync("""
            if [ -f "$1" ]; then
                printf 'f\000'
                head -c "$2" "$1"
            fi
            """, [path, (maxSize + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)], token);
        if (!output.StartsWith("f\0", StringComparison.Ordinal)) return null;
        if (Encoding.UTF8.GetByteCount(output.AsSpan(2)) > maxSize) throw new IOException("The project file is too large.");
        return output[2..];
    }

    public async Task MakeDirectoryAsync(string path, CancellationToken token)
    {
        if (IsRemote) await ShellAsync("mkdir -p -- \"$1\"", [path], token);
        else Directory.CreateDirectory(path);
    }

    public async Task EnsureWorkspacePathAsync(string root, string path, CancellationToken token)
    {
        if (!Contains(root, path) || Resolve(path, root) != path) throw new IOException($"Path is outside the workspace: {path}");
        if (IsRemote)
        {
            await ShellAsync("""
                path=$1 root=$2
                while :; do
                    [ ! -L "$path" ] || { printf 'Symbolic link at %s\n' "$path" >&2; exit 3; }
                    [ "$path" != "$root" ] || break
                    path=${path%/*}
                done
                """, [path, root], token);
            return;
        }
        for (var entry = path; Contains(root, entry); entry = Parent(entry)!)
            if (new DirectoryInfo(entry).LinkTarget is not null)
                throw new IOException($"The workspace path is a symbolic link: {entry}");
    }

    public async Task LinkAsync(string source, string destination, CancellationToken token)
    {
        if (IsRemote)
            await ShellAsync("if [ -e \"$1\" ] && [ ! -e \"$2\" ] && [ ! -L \"$2\" ]; then ln -s -- \"$1\" \"$2\"; fi", [source, destination], token);
        else if (Directory.Exists(source)) Directory.CreateSymbolicLink(destination, source);
        else if (File.Exists(source)) File.CreateSymbolicLink(destination, source);
    }

    public async Task RemoveLinkAsync(string source, string destination, CancellationToken token)
    {
        if (IsRemote)
        {
            await ShellAsync("if [ -L \"$2\" ] && [ \"$(readlink \"$2\")\" = \"$1\" ]; then unlink \"$2\"; fi",
                [source, destination], token);
        }
        else if (new FileInfo(destination).LinkTarget == source)
        {
            if (OperatingSystem.IsWindows() && Directory.Exists(destination)) Directory.Delete(destination);
            else File.Delete(destination);
        }
    }

    public async Task RemoveEmptyDirectoryAsync(string path, CancellationToken token)
    {
        if (IsRemote)
            await ShellAsync("if [ -d \"$1\" ] && [ ! -L \"$1\" ]; then rmdir \"$1\" 2>/dev/null || :; fi", [path], token);
        else if (Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is null && !Directory.EnumerateFileSystemEntries(path).Any())
            Directory.Delete(path);
    }

    public async Task<string> ShellAsync(string script, IReadOnlyList<string> args, CancellationToken token)
    {
        var result = await RunAsync("~", "/bin/sh", ["-c", script, "libercode", .. args], token);
        if (result.ExitCode != 0) throw new IOException(result.StdErr.Trim() is { Length: > 0 } error ? error : "The SSH project operation failed.");
        return result.StdOut;
    }

    public async Task<(int ExitCode, string Output)> RunScriptAsync(string root, string script,
        IReadOnlyDictionary<string, string>? environment, CancellationToken token)
    {
        if (!IsRemote) return await ProjectWorkspace.RunScriptAsync(root, script, environment, token);
        var result = await RunAsync(root, "/bin/sh", ["-c", script], token, environment: environment);
        return (result.ExitCode, (result.StdOut + "\n" + result.StdErr).Trim());
    }

    public static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(ProcessStartInfo start,
        string? input, CancellationToken token, Encoding? stdoutEncoding = null, int? maximumOutputBytes = null,
        int? maximumGitErrorBytes = null, int? boundedUtf8ErrorBytes = null)
    {
        token.ThrowIfCancellationRequested();
        start.UseShellExecute = false;
        start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.RedirectStandardInput = input is not null;
        start.StandardOutputEncoding = stdoutEncoding ?? Encoding.UTF8;
        start.StandardErrorEncoding = Encoding.UTF8;
        if (input is not null) start.StandardInputEncoding = new UTF8Encoding(false);
        var operation = GitChildDiagnostics.Track(start);
        var gitStartedAt = operation is null ? (long?)null : Stopwatch.GetTimestamp();
        using var process = Start();
        var pid = operation is null ? (int?)null : process.Id;
        GitChildDiagnostics.Publish(operation, GitChildStage.Started, pid);
        Task<string>? output = null, errors = null;
        try
        {
            using var stop = token.Register(StopOwnedProcess);
            if (stdoutEncoding is not null)
                output = ReadEncodedOutputAsync(process.StandardOutput.BaseStream, stdoutEncoding, token, maximumOutputBytes);
            else if (maximumOutputBytes is int stdoutLimit)
                output = ReadBoundedDefaultOutputAsync(process.StandardOutput.BaseStream, stdoutLimit, token);
            else
                output = process.StandardOutput.ReadToEndAsync(token);
            var errorLimit = IsGit(start.FileName)
                ? maximumGitErrorBytes ?? (stdoutEncoding == Encoding.Latin1 ? maximumOutputBytes : null)
                : null;
            errors = boundedUtf8ErrorBytes is int strictLimit
                ? ReadEncodedOutputAsync(process.StandardError.BaseStream, new UTF8Encoding(false, true), token, strictLimit)
                : errorLimit is int limit && limit >= 0
                    ? ReadGitErrorAsync(process.StandardError.BaseStream, limit, token)
                    : process.StandardError.ReadToEndAsync(token);
            if (input is not null)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), token);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(token);
            var result = (process.ExitCode, await output, await errors);
            GitChildDiagnostics.Publish(operation, GitChildStage.Exited, pid, result.ExitCode, GitElapsedMicroseconds());
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The later wait can cancel first and unwind the registration above
            // before its callback runs. We still own this exact Process here.
            StopOwnedProcess();
            ObserveFailure(output);
            ObserveFailure(errors);
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try { await process.WaitForExitAsync(grace.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or
                System.ComponentModel.Win32Exception or NotSupportedException) { }
            GitChildDiagnostics.Publish(operation, GitChildStage.Cancelled, pid, elapsedMicroseconds: GitElapsedMicroseconds());
            throw;
        }
        catch
        {
            // The stdout parser can fail before we await a simultaneous stderr overflow.
            ObserveFailure(errors);
            GitChildDiagnostics.Publish(operation, GitChildStage.Failed, pid, elapsedMicroseconds: GitElapsedMicroseconds());
            throw;
        }

        void StopOwnedProcess()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or
                AggregateException or NotSupportedException)
            {
                // Some platforms cannot enumerate or stop every descendant.
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception failure) when (failure is InvalidOperationException or
                    System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
        }

        static void ObserveFailure(Task? read)
        {
            // A descendant may retain a pipe; never wait indefinitely for EOF.
            if (read is null) return;
            _ = read.ContinueWith(static task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        long? GitElapsedMicroseconds() => gitStartedAt is { } timestamp
            ? Stopwatch.GetElapsedTime(timestamp).Ticks / TimeSpan.TicksPerMicrosecond : null;

        Process Start()
        {
            try { return Process.Start(start) ?? throw new IOException($"Could not launch {start.FileName}."); }
            catch
            {
                GitChildDiagnostics.Publish(operation, GitChildStage.StartFailed, elapsedMicroseconds: GitElapsedMicroseconds());
                throw;
            }
        }
    }

    private static async Task<string> ReadGitErrorAsync(Stream stream, int limit, CancellationToken token) =>
        (await CollectGitErrorAsync(stream, limit, token).ConfigureAwait(false)).RequireComplete();

    internal readonly record struct GitErrorOutput(string Text, int Limit, long? FirstOverflow)
    {
        internal bool Truncated => FirstOverflow.HasValue;

        internal string RequireComplete()
        {
            if (FirstOverflow is not { } length) return Text;
            // Keep the exception type handled by existing snapshot/patch callers.
            // Neither diagnostics nor the exception expose the discarded text.
            throw new InvalidDataException(FormattableString.Invariant($"Git output exceeded {Limit} bytes and was truncated."))
            {
                Data = { ["OutputLength"] = length }
            };
        }
    }

    // The byte limit is per pipe, before UTF-8 decoding. Keep draining after
    // overflow so an otherwise finite Git command can reach EOF and exit.
    internal static async Task<GitErrorOutput> CollectGitErrorAsync(Stream stream, int limit, CancellationToken token)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[4096];
        long? overflow = null;
        while (await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) is var read && read > 0)
        {
            if (overflow.HasValue) continue;
            var end = bytes.Length + read;
            if (end > limit) overflow = end;
            bytes.Write(buffer, 0, Math.Min(read, Math.Max(0, limit - (int)bytes.Length)));
        }
        token.ThrowIfCancellationRequested();
        bytes.Position = 0;
        // Match StandardError's UTF-8 fallback and BOM handling, including a
        // replacement character for a multibyte sequence cut by the cap.
        using var reader = new StreamReader(bytes, Encoding.UTF8);
        return new(reader.ReadToEnd(), limit, overflow);
    }

    private static async Task<string> ReadBoundedDefaultOutputAsync(Stream output, int maximum, CancellationToken token)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[16 * 1024];
        long observed = 0;
        while (await output.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) is var read && read > 0)
        {
            observed += read;
            // Drain after overflow so finite children can finish without a
            // blocked stdout pipe. Retain only bytes within the raw budget.
            if (observed <= maximum) bytes.Write(buffer, 0, read);
        }
        token.ThrowIfCancellationRequested();
        if (observed > maximum)
            throw new InvalidDataException(FormattableString.Invariant(
                $"Process stdout produced {observed} bytes, exceeding the {maximum} byte limit"));

        // Preserve Process.StandardOutput's default UTF-8 fallback and BOM
        // detection; the separately specified encoding path remains literal.
        bytes.Position = 0;
        using var reader = new StreamReader(bytes, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(token).ConfigureAwait(false);
    }

    private static async Task<string> ReadEncodedOutputAsync(Stream output, Encoding encoding, CancellationToken token,
        int? maximumOutputBytes)
    {
        // Do not let the Process StreamReader interpret or strip a BOM.
        using var bytes = new MemoryStream();
        if (maximumOutputBytes is not int maximum)
            await output.CopyToAsync(bytes, token);
        else
        {
            var buffer = new byte[16 * 1024];
            var oversized = false;
            while (await output.ReadAsync(buffer.AsMemory(), token) is var read && read > 0)
            {
                if (oversized || bytes.Length + read > maximum) { oversized = true; continue; }
                bytes.Write(buffer, 0, read);
            }
            // Drain excess output so the child cannot block on a full pipe.
            // Never send the partial patch into Git's structural parser.
            if (oversized) throw new InvalidDataException("Git output exceeds the bounded preview size.");
        }
        return encoding.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
    }

    private static Task<(int ExitCode, string StdOut, string StdErr)> RunLocalAsync(
        string directory, string executable, IReadOnlyList<string> args, string? input,
        IReadOnlyDictionary<string, string>? environment, CancellationToken token)
    {
        var start = BuildLocalStartInfo(directory, executable, args, environment, OperatingSystem.IsWindows());
        return RunProcessAsync(start, input, token);
    }

    private static bool IsGit(string executable)
    {
        var fileName = Path.GetFileName(executable);
        return fileName.Equals("git", StringComparison.OrdinalIgnoreCase) ||
            fileName.Equals("git.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static ProcessStartInfo BuildLocalStartInfo(string directory, string executable, IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string>? environment, bool windows)
    {
        var start = new ProcessStartInfo(executable) { WorkingDirectory = directory };
        var git = IsGit(executable);
        if (git) ClearInheritedGitRepositorySelectors(start.Environment);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        if (environment is not null)
            foreach (var (key, value) in environment) start.Environment[key] = value;
        if (git && windows) EnableWindowsGitLongPaths(start.Environment);
        return start;
    }

    private static void EnableWindowsGitLongPaths(IDictionary<string, string?> environment)
    {
        // Append to the declared Git configuration, not to any stale
        // variables left beyond the active count. Leave malformed existing
        // counts untouched so Git still reports the original configuration error.
        const string countKey = "GIT_CONFIG_COUNT";
        var count = 0;
        if (environment.TryGetValue(countKey, out var raw) &&
            (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count == int.MaxValue))
            return;
        var slot = count.ToString(CultureInfo.InvariantCulture);
        environment["GIT_CONFIG_KEY_" + slot] = "core.longpaths";
        environment["GIT_CONFIG_VALUE_" + slot] = "true";
        environment[countKey] = (count + 1).ToString(CultureInfo.InvariantCulture);
    }

    internal static void ClearInheritedGitRepositorySelectors(IDictionary<string, string?> environment)
    {
        // Git hooks and rebase/bisect can export repository selectors for
        // their own context. Native project calls use their explicit cwd.
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        string[] selectors =
        [
            "GIT_DIR", "GIT_WORK_TREE", "GIT_COMMON_DIR", "GIT_INDEX_FILE",
            "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_SHALLOW_FILE"
        ];
        foreach (var key in environment.Keys.Where(key => selectors.Contains(key, comparison)).ToArray())
            environment.Remove(key);
    }

}
