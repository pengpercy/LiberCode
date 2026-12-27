using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LiberCode.Contracts;
using LiberCode.Core.Projects;

namespace LiberCode.Providers;

public sealed record NativeSessionCandidate(ProviderInstanceInfo Provider, string File, string Id, string Folder,
    string Title, DateTimeOffset? UpdatedAt, DateTimeOffset? SourceModifiedAt = null);

public sealed record NativeSessionMessage(string Role, string Content, DateTimeOffset? CreatedAt);
public sealed record NativeSessionHistory(NativeSessionCandidate Candidate, string Model, IReadOnlyList<NativeSessionMessage> Messages)
{
    public int OmittedMessageCount { get; init; }
}

public sealed partial class ProviderSetup
{
    private const int NativeSessionLimit = 600;
    private const int MetadataCharacters = 65536;
    private const int HistoryCharacters = 16 * 1024 * 1024;
    private static readonly string[] SourceTimestampFormats =
        ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
         "yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"];

    public static bool SupportsSessionImport(ProviderDriverKind driver) =>
        driver is ProviderDriverKind.Codex or ProviderDriverKind.Claude or ProviderDriverKind.Pi;

    /// <summary>Keep the first configured source for each local driver and history directory.</summary>
    public static IEnumerable<ProviderInstanceInfo> DistinctNativeSessionSources(IEnumerable<ProviderInstanceInfo> sources)
    {
        var seen = new Dictionary<ProviderDriverKind, HashSet<string>>();
        foreach (var source in sources)
        {
            if (!SupportsSessionImport(source.Driver)) continue;
            if (source.Configuration?.RemoteHost is not { Length: > 0 })
            {
                // Match the scanner's own home and tilde expansion. Do not follow
                // links or unify different hosts, parsers or native session IDs.
                string? root;
                try { root = NativeSessionRoot(source); }
                catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
                {
                    // Leave invalid roots to the per-instance scan error path.
                    root = null;
                }
                if (!seen.TryGetValue(source.Driver, out var roots))
                    seen[source.Driver] = roots = new(ProjectWorkspace.PathComparer);
                if (root is not null && !roots.Add(root)) continue;
            }
            yield return source;
        }
    }

    public async Task<IReadOnlyList<NativeSessionCandidate>> ScanNativeSessionsAsync(ProviderInstanceInfo provider, CancellationToken token)
    {
        if (!SupportsSessionImport(provider.Driver)) return [];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var root = NativeSessionRoot(provider);
        var host = provider.Configuration?.RemoteHost ?? "";
        var candidates = new List<NativeSessionCandidate>();
        if (host.Length == 0)
        {
            if (!Directory.Exists(root)) return [];
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4,
                AttributesToSkip = FileAttributes.ReparsePoint };
            var files = new DirectoryInfo(root).EnumerateFiles("*.jsonl", options)
                .Where(file => IsNativeTranscript(provider.Driver, Path.GetRelativePath(root, file.FullName).Replace(Path.DirectorySeparatorChar, '/')))
                .Take(10000).OrderByDescending(file => file.LastWriteTimeUtc)
                .ThenBy(file => file.FullName, StringComparer.Ordinal).Take(NativeSessionLimit).ToArray();
            // One aggregate allowance per local Claude scan; never shared with remote paths.
            var largeClaudeImage = provider.Driver == ProviderDriverKind.Claude ? new ClaudeLargeInitialImageMetadata() : null;
            foreach (var file in files)
            {
                timeout.Token.ThrowIfCancellationRequested();
                try
                {
                    using var input = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(input);
                    var metadata = await ReadBoundedAsync(reader, MetadataCharacters, timeout.Token);
                    var relative = Path.GetRelativePath(root, file.FullName).Replace(Path.DirectorySeparatorChar, '/');
                    var modified = file.LastWriteTimeUtc;
                    var history = ParseNativeHistory(provider, relative, metadata, modified);
                    if (history is null && largeClaudeImage is not null &&
                        await largeClaudeImage.TryCompleteAsync(reader, metadata, MetadataCharacters, timeout.Token).ConfigureAwait(false) is { } completed)
                    {
                        var expanded = ParseNativeHistory(provider, relative, completed.Metadata, modified);
                        timeout.Token.ThrowIfCancellationRequested();
                        if (expanded is not null && expanded.Candidate.Id == completed.SessionId &&
                            expanded.Candidate.Folder == completed.Folder && expanded.Messages.Any(message => message.Role == "user"))
                            history = expanded;
                    }
                    if (history is not null) candidates.Add(history.Candidate);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            // A new compressed-only route never changes ordinary plain
            // lookup precedence or the existing SSH/default-home boundary.
            if (LinuxCodexCompressedHistory.CanUse(provider, root) && files.Length < NativeSessionLimit)
            {
                var plainIds = candidates.Select(candidate => candidate.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var snapshot in LinuxCodexCompressedHistory.Scan(root, NativeSessionLimit - files.Length, plainIds, timeout.Token))
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    if (!plainIds.Contains(snapshot.Id) &&
                        ParseNativeHistory(provider, snapshot.Relative, snapshot.Text, snapshot.ModifiedAt) is { } history &&
                        history.Candidate.Id == snapshot.Id && history.Messages.Any(message => message.Role == "user"))
                        candidates.Add(history.Candidate);
                }
            }
        }
        else
        {
            const string script = """
                find . -type f -name '*.jsonl' ! -path '*/subagents/*' ! -path '*/tool-results/*' -mtime -365 -exec sh -c '
                    for file do
                        printf "%s\000" "$file"
                        mtime=$(stat -c %Y "$file" 2>/dev/null || stat -f %m "$file" 2>/dev/null)
                        printf "%s\000" "$mtime"
                        head -c 65536 "$file" 2>/dev/null
                        printf "\000"
                    done
                ' session-scan {} +
                """;
            var data = await ReadSshHistoryAsync(host, root, script, NativeSessionLimit * (MetadataCharacters + 512), timeout.Token);
            var frames = data.Split('\0');
            for (var i = 0; i + 3 < frames.Length && candidates.Count < NativeSessionLimit; i += 3)
            {
                var file = frames[i];
                if (file.StartsWith("./", StringComparison.Ordinal)) file = file[2..];
                if (!IsNativeTranscript(provider.Driver, file)) continue;
                var mtime = long.TryParse(frames[i + 1], out var seconds) && seconds is > 0 and < 253402300799
                    ? DateTimeOffset.FromUnixTimeSeconds(seconds) : (DateTimeOffset?)null;
                if (ParseNativeHistory(provider, file, frames[i + 2], mtime) is { } history)
                    candidates.Add(history.Candidate);
            }
        }

        var distinct = new List<NativeSessionCandidate>();
        foreach (var group in candidates.GroupBy(item => item.Id, StringComparer.Ordinal))
        {
            // The provider's native resume key is the ID, not the transcript
            // path. Copies from distinct local repos are not interchangeable.
            if (host.Length == 0 && HasConflictingLocalFolder(group)) continue;

            var copies = group.OrderByDescending(item => item.SourceModifiedAt)
                .ThenByDescending(item => item.UpdatedAt)
                .ThenBy(item => item.File, StringComparer.Ordinal).ToArray();
            if (copies.Length == 1)
            {
                // Leave ordinary discovery as a bounded preview, even if a large
                // metadata record pushes its first prompt beyond the preview limit.
                distinct.Add(copies[0]);
                continue;
            }

            // The preview may not yet contain the dated user rows. Choose the
            // newest readable physical copy, but expose its validated source
            // activity rather than the preview or the file's modification time.
            foreach (var copy in copies)
            {
                timeout.Token.ThrowIfCancellationRequested();
                try
                {
                    distinct.Add((await ReadNativeSessionAsync(copy, timeout.Token)).Candidate);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        return distinct.OrderByDescending(item => item.UpdatedAt)
            .ThenByDescending(item => item.UpdatedAt is null ? item.SourceModifiedAt : null)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ThenBy(item => item.File, StringComparer.Ordinal).ToArray();
    }

    private static bool HasConflictingLocalFolder(IEnumerable<NativeSessionCandidate> candidates)
    {
        string? expectedFolder = null;
        foreach (var candidate in candidates)
        {
            // Textual aliases such as directory/. and a trailing separator are
            // still the same folder. Do not follow symlinks or read project data.
            string folder;
            try { folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate.Folder)); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { return true; }
            if (expectedFolder is not null && !ProjectWorkspace.PathComparer.Equals(expectedFolder, folder)) return true;
            expectedFolder = folder;
        }
        return false;
    }

    public async Task<NativeSessionHistory> ReadNativeSessionAsync(NativeSessionCandidate candidate, CancellationToken token)
    {
        var compressed = candidate.File.EndsWith(".jsonl.zst", StringComparison.Ordinal);
        if (!compressed && !IsNativeTranscript(candidate.Provider.Driver, candidate.File))
            throw new IOException("Invalid native transcript path.");
        string root;
        try { root = NativeSessionRoot(candidate.Provider); }
        catch (Exception error) when (compressed && error is (ArgumentException or IOException or NotSupportedException))
        { throw new IOException("The selected compressed native transcript is unavailable."); }
        var host = candidate.Provider.Configuration?.RemoteHost ?? "";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var modified = candidate.SourceModifiedAt;
        string data;
        if (compressed)
        {
            if (!LinuxCodexCompressedHistory.CanUse(candidate.Provider, root) ||
                !LinuxCodexCompressedHistory.TryRolloutId(candidate.File, out var id) || id != candidate.Id ||
                await Task.Run(() => LinuxCodexCompressedHistory.Read(root, candidate.File, candidate.Id, timeout.Token),
                    timeout.Token).ConfigureAwait(false) is not { } snapshot)
                throw new IOException("The selected compressed native transcript is unavailable.");
            data = snapshot.Text;
            modified = snapshot.ModifiedAt;
        }
        else if (host.Length > 0)
        {
            var path = "./" + candidate.File;
            // The scanner returns paths relative to the history directory. Verify the selected
            // file and all its parents are real entries before reading it on the SSH device.
            var script = "file=" + ShellToken(path) + """
                ; [ -f "$file" ] || exit 4
                p=$file
                while [ "$p" != . ]; do
                    [ ! -L "$p" ] || exit 4
                    p=${p%/*}
                done
                head -c 16777216 "$file"
                """;
            data = await ReadSshHistoryAsync(host, root, script, HistoryCharacters, timeout.Token);
        }
        else
        {
            var path = Path.Combine(root, candidate.File);
            for (var entry = path; entry != root; entry = Path.GetDirectoryName(entry)!)
                if (new FileInfo(entry).LinkTarget is not null)
                    throw new IOException("The native transcript is a symbolic link.");
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            data = await ReadBoundedAsync(reader, HistoryCharacters, timeout.Token);
        }

        var history = ParseNativeHistory(candidate.Provider, candidate.File, data, modified);
        if (history is null || history.Candidate.Id != candidate.Id || history.Candidate.Folder != candidate.Folder ||
            !history.Messages.Any(message => message.Role == "user"))
            throw new IOException("The selected transcript changed or contains no conversation.");
        return history;
    }

    private static string NativeSessionRoot(ProviderInstanceInfo provider)
    {
        var home = provider.Configuration?.HomePath;
        var remote = provider.Configuration?.RemoteHost is { Length: > 0 };
        var defaultHome = provider.Driver switch
        {
            ProviderDriverKind.Codex => ".codex",
            ProviderDriverKind.Claude => ".claude",
            _ => ".pi/agent"
        };
        if (string.IsNullOrWhiteSpace(home))
            home = remote ? "~/" + defaultHome : Path.Combine(UserHome, defaultHome);
        if (!remote)
        {
            if (home == "~") home = UserHome;
            else if (home.StartsWith("~/", StringComparison.Ordinal)) home = Path.Combine(UserHome, home[2..]);
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(home, provider.Driver == ProviderDriverKind.Claude ? "projects" : "sessions")));
        }
        return home.TrimEnd('/') + (provider.Driver == ProviderDriverKind.Claude ? "/projects" : "/sessions");
    }

    private static bool IsNativeTranscript(ProviderDriverKind driver, string path)
    {
        var parts = path.Split('/');
        if (parts.Any(part => part is "" or "." or ".." or "subagents" or "tool-results") ||
            !path.EndsWith(".jsonl", StringComparison.Ordinal) || Path.IsPathRooted(path) || path.Contains('\\'))
            return false;
        return driver == ProviderDriverKind.Codex ? parts.Length is >= 1 and <= 4 : parts.Length == 2;
    }

    private static async Task<string> ReadSshHistoryAsync(string host, string root, string script, int maxCharacters, CancellationToken token)
    {
        if (!IsValidSshHost(host)) throw new InvalidOperationException("Invalid SSH device.");
        var launch = new ProviderLaunch("/bin/sh", [], new Dictionary<string, string>(), new(host, root));
        using var process = Process.Start(StartInfo(launch, ["-c", script]))
            ?? throw new IOException("Could not launch OpenSSH.");
        using var cancel = token.Register(() => ProviderProcess.Stop(process));
        var errors = ReadBoundedAsync(process.StandardError, 8192, token);
        try
        {
            var output = await ReadBoundedAsync(process.StandardOutput, maxCharacters, token);
            if (output.Length == maxCharacters) return output;
            await process.WaitForExitAsync(token);
            var error = await errors;
            if (process.ExitCode == 2 && output.Length == 0) return "";
            if (process.ExitCode != 0) throw new IOException($"SSH transcript read failed ({process.ExitCode}). {error.Trim()}");
            return output;
        }
        finally { ProviderProcess.Stop(process); }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, int limit, CancellationToken token)
    {
        var buffer = new char[Math.Min(8192, limit)];
        var result = new StringBuilder();
        while (result.Length < limit)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit - result.Length)), token);
            if (count == 0) break;
            result.Append(buffer, 0, count);
        }
        return result.ToString();
    }

    public static NativeSessionHistory? ParseNativeHistory(ProviderInstanceInfo provider, string file, string data, DateTimeOffset? sourceModifiedAt)
    {
        var parsed = new List<TranscriptEntry>();
        DateTimeOffset? activityAt = null;
        var driver = provider.Driver;
        string id = "", folder = "", title = "", model = "";
        string? firstClaudeRequestTitle = null;
        string? firstBareLocalClaudeCommand = null;
        var hasLocalClaudeReply = false;
        var localClaude = driver == ProviderDriverKind.Claude && provider.Configuration?.RemoteHost is not { Length: > 0 };
        foreach (var line in data.AsSpan().EnumerateLines())
        {
            if (line.IsEmpty) continue;
            JsonDocument document;
            try { document = JsonDocument.Parse(line.ToString()); }
            catch (JsonException) { continue; }
            using (document)
            {
                var record = document.RootElement;
                var type = Text(record, "type");
                var payload = driver == ProviderDriverKind.Codex ? Field(record, "payload") : record;
                if (type is "session_meta" or "session")
                {
                    var source = Field(payload, "source");
                    if (Field(source, "subagent").ValueKind != JsonValueKind.Undefined ||
                        Field(source, "subAgent").ValueKind != JsonValueKind.Undefined) return null;
                    if (id.Length == 0) id = Text(payload, "id", "session_id").Trim();
                    if (folder.Length == 0) folder = Text(payload, "cwd");
                }
                if (driver == ProviderDriverKind.Claude)
                {
                    if (Field(record, "isSidechain").ValueKind == JsonValueKind.True ||
                        Field(record, "isMeta").ValueKind == JsonValueKind.True ||
                        Field(record, "isCompactSummary").ValueKind == JsonValueKind.True) continue;
                    if (folder.Length == 0) folder = Text(record, "cwd");
                    if (id.Length == 0) id = Text(record, "sessionId").Trim();
                    if (Text(record, "customTitle", "aiTitle") is { Length: > 0 } named) title = named;
                }
                if (driver == ProviderDriverKind.Pi && type == "session_info" && Text(record, "name") is { Length: > 0 } name)
                    title = name;
                if ((type is "turn_context" or "model_change") && Text(payload, "model", "modelId") is { Length: > 0 } selected)
                    model = selected;
                var timestamp = SourceTimestamp(Text(record, "timestamp"));
                if (timestamp is null && driver == ProviderDriverKind.Codex && type == "session_meta")
                    timestamp = SourceTimestamp(Text(payload, "timestamp"));
                var message = driver == ProviderDriverKind.Codex ? payload : Field(record, "message");
                var kind = Text(payload, "type");
                var role = Text(message, "role");
                if (role.Length == 0 && driver == ProviderDriverKind.Claude && type is "user" or "assistant")
                    role = type;
                var content = "";
                var preserveLeadingWhitespace = false;
                var canonicalCodex = driver == ProviderDriverKind.Codex && type == "event_msg" && kind == "user_message";
                if (canonicalCodex)
                {
                    role = "user";
                    content = Text(payload, "message");
                }
                else if (driver == ProviderDriverKind.Codex && type == "response_item" && kind == "message" ||
                    driver == ProviderDriverKind.Claude && type is "user" or "assistant" ||
                    driver == ProviderDriverKind.Pi && type == "message")
                {
                    content = ReadTranscriptText(Field(message, "content"));
                    if (role == "assistant" && Text(message, "model") is { Length: > 0 } messageModel &&
                        (driver != ProviderDriverKind.Claude || messageModel.Trim() != "<synthetic>"))
                        model = messageModel;
                    if (driver == ProviderDriverKind.Claude && role == "user" &&
                        ClaudeDesktopScratchReminder().Match(content) is { Success: true } reminder)
                    {
                        content = content[reminder.Length..];
                        preserveLeadingWhitespace = true;
                    }
                }

                // Historical local Claude UI envelope only; never interpret an
                // inline, quoted, fenced or partially matching wrapper.
                string? canonicalClaudeTitle = null;
                if (localClaude && type == "user" && role == "user" && !preserveLeadingWhitespace)
                {
                    if (ClaudeArgumentCommandEnvelope().Match(content) is { Success: true } typed &&
                        !string.IsNullOrWhiteSpace(typed.Groups[2].Value))
                    {
                        canonicalClaudeTitle = typed.Groups[2].Value.Trim();
                        content = typed.Groups[1].Value + " " + canonicalClaudeTitle;
                    }
                    else if (ClaudeShellInputEnvelope().Match(content) is { Success: true } shell)
                    {
                        content = "!" + shell.Groups[1].Value;
                        canonicalClaudeTitle = "";
                    }
                    else if (ClaudeGeneratedUserEnvelope().IsMatch(content))
                    {
                        content = "";
                    }
                }
                var bareClaudeCommand = localClaude && role == "user" && !preserveLeadingWhitespace &&
                    ClaudeBareCommandEnvelope().Match(content) is { Success: true } command
                    ? command.Groups[1].Value : null;
                if (bareClaudeCommand is not null)
                {
                    firstBareLocalClaudeCommand ??= bareClaudeCommand;
                    content = bareClaudeCommand;
                }
                NativeSessionMessage? visible = null;
                if (role is "user" or "assistant" && !string.IsNullOrWhiteSpace(content) &&
                    !content.StartsWith("<environment_context>", StringComparison.Ordinal) &&
                    !content.StartsWith("# AGENTS.md instructions for ", StringComparison.Ordinal) &&
                    !content.StartsWith("<local-command-caveat>", StringComparison.Ordinal))
                    visible = new(role, preserveLeadingWhitespace ? content.TrimEnd() : content.Trim(), timestamp);
                if (localClaude && role == "assistant" && visible is not null &&
                    Text(message, "model").Trim() != "<synthetic>") hasLocalClaudeReply = true;
                if (driver == ProviderDriverKind.Claude && role == "user" && visible is not null &&
                    bareClaudeCommand is null && firstClaudeRequestTitle is null)
                {
                    var prompt = canonicalClaudeTitle ?? ClaudeProjectTitlePreamble().Replace(visible.Content, "", 1);
                    if (!string.IsNullOrWhiteSpace(prompt)) firstClaudeRequestTitle = prompt;
                }
                if ((visible is not null || type is "session" or "session_meta") &&
                    timestamp is { } known && (activityAt is null || known > activityAt.Value))
                    activityAt = known;
                // Codex assistant records close a turn even if they have no visible text.
                // Keep them as boundaries so a reused native turn ID is not deduplicated
                // against an unrelated prompt earlier in the file.
                var codexAssistantBoundary = driver == ProviderDriverKind.Codex &&
                    type == "response_item" && kind == "message" && role == "assistant";
                var codexTurnId = driver == ProviderDriverKind.Codex && !canonicalCodex &&
                    type == "response_item" && kind == "message" && role == "user"
                    ? Text(Field(payload, "internal_chat_message_metadata_passthrough"), "turn_id") : "";
                if (visible is not null || codexAssistantBoundary || driver == ProviderDriverKind.Pi)
                    parsed.Add(new(Text(record, "id"), Text(record, "parentId"), visible, canonicalCodex,
                        string.IsNullOrWhiteSpace(codexTurnId) ? null : codexTurnId, codexAssistantBoundary));
            }
        }

        if (provider.Configuration?.RemoteHost is { Length: > 0 }
                ? !folder.StartsWith('/') : !Path.IsPathFullyQualified(folder)) return null;
        // Claude and Pi can identify an otherwise usable transcript by its basename.
        // A Codex rollout basename includes a timestamp and is not a session ID.
        var useFileIdentity = id.Length == 0;
        if (useFileIdentity)
        {
            if (driver is not (ProviderDriverKind.Claude or ProviderDriverKind.Pi) ||
                !IsNativeTranscript(driver, file)) return null;
            id = Path.GetFileNameWithoutExtension(file).Trim();
            if (id.Length == 0) return null;
        }
        IEnumerable<TranscriptEntry> entries = driver switch
        {
            ProviderDriverKind.Pi => ActivePiHistory(parsed),
            ProviderDriverKind.Codex => CanonicalCodexHistory(parsed),
            _ => parsed
        };
        var messages = entries.Select(item => item.Message).OfType<NativeSessionMessage>().ToArray();
        var firstUser = messages.FirstOrDefault(message => message.Role == "user");
        if (useFileIdentity && firstUser is null) return null;
        if (firstBareLocalClaudeCommand is not null && firstClaudeRequestTitle is null && !hasLocalClaudeReply)
            return null;
        if (title.Length == 0) title = (driver == ProviderDriverKind.Claude
            ? firstClaudeRequestTitle ?? firstBareLocalClaudeCommand : firstUser?.Content) ??
            Path.GetFileNameWithoutExtension(file);
        title = title.Split('\n', 2)[0].Trim();
        if (title.Length > 120) title = title[..120];

        const int maximumMessages = 200;
        var retained = messages.TakeLast(maximumMessages).ToArray();
        if (localClaude && firstUser is not null && messages.Length > maximumMessages &&
            !retained.Any(message => ReferenceEquals(message, firstUser)))
        {
            // Preserve the actual request anchoring the transcript, not a synthetic
            // prompt. Keep the latest 199 visible records and the same hard cap.
            retained[0] = firstUser;
        }
        return new(new(provider, file, id, folder, title, activityAt, sourceModifiedAt?.ToUniversalTime()), model, retained)
        {
            OmittedMessageCount = localClaude ? messages.Length - retained.Length : 0
        };
    }

    [GeneratedRegex(@"\A<command-name>(/[A-Za-z][A-Za-z0-9:_-]{0,127})</command-name>\s*<command-message>[^<]*</command-message>\s*<command-args>([^<]*)</command-args>\s*\z", RegexOptions.NonBacktracking)]
    private static partial Regex ClaudeArgumentCommandEnvelope();

    [GeneratedRegex(@"\A<bash-input>([^<]+)</bash-input>\s*\z", RegexOptions.NonBacktracking)]
    private static partial Regex ClaudeShellInputEnvelope();

    [GeneratedRegex(@"\A(?:<local-command-stdout>[^<]*</local-command-stdout>|<bash-stdout>[^<]*</bash-stdout>(?:\s*<bash-stderr>[^<]*</bash-stderr>)?|<task-notification>\s*<task-id>[^<]+</task-id>\s*<status>[^<]+</status>\s*</task-notification>|\[Request interrupted by user(?: for tool use)?\])\s*\z", RegexOptions.NonBacktracking)]
    private static partial Regex ClaudeGeneratedUserEnvelope();

    [GeneratedRegex(@"\A<command-name>(/[A-Za-z][A-Za-z0-9:_-]{0,127})</command-name>\s*\z", RegexOptions.NonBacktracking)]
    private static partial Regex ClaudeBareCommandEnvelope();

    [GeneratedRegex(@"\A<system-reminder>\s*The user started this session without choosing a project folder, so your working directory is a scratch workspace the app created for it:[\s\S]*?</system-reminder>(?:\r?\n)?", RegexOptions.NonBacktracking)]
    private static partial Regex ClaudeDesktopScratchReminder();

    [GeneratedRegex("""\A<project id="chan_[^"\s]+" type="project">(?:[\s\S]*?</project>\s*|\z)""", RegexOptions.NonBacktracking)]
    private static partial Regex ClaudeProjectTitlePreamble();

    private static DateTimeOffset? SourceTimestamp(string text)
    {
        // A partial time, date without zone, or localized string is not an
        // instant. DateTimeOffset.TryParse would otherwise invent missing parts.
        return DateTimeOffset.TryParseExact(text.Trim(), SourceTimestampFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var timestamp)
            ? timestamp : null;
    }

    private sealed record TranscriptEntry(string Id, string Parent, NativeSessionMessage? Message, bool CanonicalCodex,
        string? CodexTurnId, bool CodexAssistantBoundary);

    private static IEnumerable<TranscriptEntry> CanonicalCodexHistory(List<TranscriptEntry> entries)
    {
        var turn = new List<TranscriptEntry>();
        foreach (var entry in entries)
        {
            if (!entry.CodexAssistantBoundary)
            {
                turn.Add(entry);
                continue;
            }

            foreach (var message in CanonicalCodexTurn(turn))
                yield return message;
            turn.Clear();
            if (entry.Message is not null) yield return entry;
        }

        foreach (var message in CanonicalCodexTurn(turn))
            yield return message;
    }

    private static IReadOnlyList<TranscriptEntry> CanonicalCodexTurn(List<TranscriptEntry> entries)
    {
        // A response copy with a verified turn ID and the same text as a user event
        // establishes which other response messages in that turn are runtime context.
        // Missing or malformed turn metadata is never sufficient proof to drop text.
        var canonicalTexts = entries.Where(entry => entry.CanonicalCodex)
            .Select(entry => entry.Message!.Content).ToHashSet(StringComparer.Ordinal);
        var representedTurns = entries.Where(entry => !entry.CanonicalCodex && entry.CodexTurnId is not null &&
                canonicalTexts.Contains(entry.Message!.Content))
            .Select(entry => entry.CodexTurnId!).ToHashSet(StringComparer.Ordinal);
        var seenCanonical = new HashSet<string>(StringComparer.Ordinal);
        var latestResponseIndex = new Dictionary<string, Stack<int>>(StringComparer.Ordinal);
        var visible = new List<TranscriptEntry?>();
        foreach (var entry in entries)
        {
            var content = entry.Message!.Content;
            if (entry.CanonicalCodex)
            {
                if (latestResponseIndex.TryGetValue(content, out var earlierCopies) && earlierCopies.TryPop(out var duplicate))
                    visible[duplicate] = null;
                seenCanonical.Add(content);
            }
            else
            {
                if ((entry.CodexTurnId is { } turn && representedTurns.Contains(turn)) || seenCanonical.Contains(content))
                    continue;
                if (!latestResponseIndex.TryGetValue(content, out var earlierCopies))
                    latestResponseIndex.Add(content, earlierCopies = new Stack<int>());
                earlierCopies.Push(visible.Count);
            }
            visible.Add(entry);
        }
        return visible.OfType<TranscriptEntry>().ToArray();
    }

    private static IReadOnlyList<TranscriptEntry> ActivePiHistory(List<TranscriptEntry> entries)
    {
        var indexed = entries.Where(entry => entry.Id.Length > 0).GroupBy(entry => entry.Id)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        if (indexed.Count == 0) return entries;
        var branch = new Stack<TranscriptEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var entry = entries.LastOrDefault(item => item.Id.Length > 0); entry is not null && seen.Add(entry.Id);
             entry = indexed.GetValueOrDefault(entry.Parent))
            branch.Push(entry);
        return branch.ToArray();
    }

    private static string ReadTranscriptText(JsonElement content) =>
        content.ValueKind switch
        {
            JsonValueKind.String => content.GetString() ?? "",
            JsonValueKind.Array => string.Join("\n", content.EnumerateArray()
                .Where(block => Text(block, "type") is "text" or "input_text" or "output_text").Select(block => Text(block, "text"))),
            _ => ""
        };
}
