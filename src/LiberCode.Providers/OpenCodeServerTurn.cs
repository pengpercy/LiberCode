using System.Globalization;
using System.Text.RegularExpressions;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using static LiberCode.Providers.ProviderWire;

namespace LiberCode.Providers;

internal static class OpenCodeServerTurn
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false });

    internal static ProviderStreamEvent ProjectToolActivity(JsonElement part)
    {
        var state = part.Field("state");
        var status = state.Text("status");
        var tool = part.Text("tool");
        var kind = status is "completed" or "error" ? ProviderStreamEventKind.ToolCallCompleted : ProviderStreamEventKind.ToolCallStarted;
        // T3's glob output is a listing: a filename containing :line:
        // must not accidentally become a match. Only native grep opts in.
        var input = state.Field("input");
        var activityId = part.Text("id");
        var grep = status == "completed" && string.Equals(tool, "grep", StringComparison.OrdinalIgnoreCase);
        var rawSearch = grep ? state.Text("output") : null;
        var searchRoot = grep ? input.Text("path") ?? input.Text("filePath") : null;
        var searchOutput = grep ? GrepOutput.FormatForTimeline(rawSearch, searchRoot) : null;
        var searchDisplay = grep && activityId is { Length: > 0 and <= 512 } &&
            !string.IsNullOrWhiteSpace(activityId) && !activityId.Any(char.IsControl)
            ? GrepOutput.ProjectDisplay(rawSearch, searchRoot, input.Text("pattern"), searchOutput) : null;
        // Only a terminal shell tool owns this numeric metadata. Do not
        // infer a command outcome from text, partial running frames, or other tools.
        var shell = tool is "shell" or "bash" or "powershell";
        var exit = shell && kind == ProviderStreamEventKind.ToolCallCompleted ? state.Field("metadata").Field("exit") : default;
        int? exitCode = exit.ValueKind == JsonValueKind.Number && exit.TryGetInt32(out var code) ? code : null;
        return new(kind, state.Text("title") ?? tool ?? "OpenCode tool", tool, Detail: searchOutput ?? ReadCompletedExcerpt(part) ?? CompletedAddPatchExcerpt(part) ?? CompletedEditDeletionExcerpt(part),
            ActivityId: activityId, Activity: shell ? ActivityKind.Command : null,
            ToolFailed: status == "error" || exitCode is not null and not 0)
        {
            CommandExitCode = exitCode,
            SearchDisplay = searchDisplay,
        };
    }

    // Exact completed OpenCode edit deletion: disclose only the two
    // already-received bounded literal input strings in the existing inert
    // work-log output. An explicit empty newString is authoritative; neither
    // the optional fallback nor the path is displayed, retained or resolved.
    // This is a JSON view of those two supplied values, not a generated diff,
    // recorded edit, file reference, read, tool invocation or authority.
    private static string? CompletedEditDeletionExcerpt(JsonElement part)
    {
        if (SafeWireString(part.Field("type")) != "tool" || part.Text("tool") != "edit" ||
            !UniqueKnownFields(part, "id", "type", "tool", "state", "sessionID", "messageID", "callID", "metadata") ||
            part.Text("id") is not { Length: > 0 and <= 512 } id ||
            string.IsNullOrWhiteSpace(id) || !OrdinaryDisplay(id, false) ||
            part.Field("metadata").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            return null;
        var state = part.Field("state");
        if (!UniqueKnownFields(state, "status", "title", "input", "output", "metadata", "time") ||
            state.Text("status") != "completed" ||
            state.Field("output").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) ||
            state.Field("metadata").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            return null;

        var input = state.Field("input");
        var pathField = input.Field("filePath");
        var oldField = input.Field("oldString");
        var emptyField = input.Field("newString");
        var fallback = input.Field("newText");
        if (!UniqueKnownFields(input, "filePath", "oldString", "newString", "newText") ||
            pathField.ValueKind != JsonValueKind.String || pathField.GetRawText().Length > 6 * 256 + 2 ||
            SafeWireString(pathField) is not { Length: > 0 and <= 256 } path ||
            path.Split('/').Any(segment => segment.Length == 0 || segment is "." or ".." ||
                !segment.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.')) ||
            oldField.ValueKind != JsonValueKind.String || oldField.GetRawText().Length > 6 * 4096 + 2 ||
            SafeWireString(oldField) is not { Length: >= 2 and <= 4096 } oldText ||
            oldText[^1] != '\n' || string.IsNullOrWhiteSpace(oldText[..^1]) ||
            !OrdinaryDisplay(oldText[..^1], false) ||
            emptyField.ValueKind != JsonValueKind.String || emptyField.GetRawText().Length != 2 ||
            SafeWireString(emptyField) != "")
            return null;

        // A legacy fallback may be present in this exact wire shape. Check
        // that it is ordinary bounded string data, but never use its content.
        if (fallback.ValueKind != JsonValueKind.Undefined &&
            (fallback.ValueKind != JsonValueKind.String || fallback.GetRawText().Length > 6 * 256 + 2 ||
             SafeWireString(fallback) is not { Length: <= 256 } ignored || !OrdinaryDisplay(ignored, false)))
            return null;

        var literal = string.Concat("{\"oldString\":", oldField.GetRawText(),
            ",\"newString\":", emptyField.GetRawText(), "}");
        return TimelineToolOutput.RetainTail(literal) == literal ? literal : null;
    }

    // A completed native simple add can carry its already-reported full
    // Index: patch in metadata. Expose that exact bounded literal only;
    // never infer a file reference, recorded edit, file contents or authority.
    private static string? CompletedAddPatchExcerpt(JsonElement part)
    {
        if (SafeWireString(part.Field("type")) != "tool" || part.Text("tool") != "apply_patch" ||
            !UniqueKnownFields(part, "id", "type", "tool", "state", "sessionID", "messageID", "callID", "metadata") ||
            part.Text("id") is not { Length: > 0 and <= 512 } id ||
            string.IsNullOrWhiteSpace(id) || !OrdinaryDisplay(id, false))
            return null;
        var state = part.Field("state");
        if (!UniqueKnownFields(state, "status", "title", "input", "output", "metadata", "time") ||
            state.Text("status") != "completed")
            return null;
        var input = state.Field("input");
        var metadata = state.Field("metadata");
        if (!UniqueKnownFields(input, "patchText") || !UniqueKnownFields(metadata, "diff", "files") ||
            input.Field("patchText") is not { ValueKind: JsonValueKind.String } payload ||
            metadata.Field("diff") is not { ValueKind: JsonValueKind.String } diff ||
            payload.GetRawText().Length > 6 * TimelineToolOutput.MaximumCharacters + 2 ||
            diff.GetRawText().Length > 6 * TimelineToolOutput.MaximumCharacters + 2 ||
            SafeWireString(payload) is not { Length: > 0 and <= TimelineToolOutput.MaximumCharacters } patchText ||
            SafeWireString(diff) is not { Length: > 0 and <= TimelineToolOutput.MaximumCharacters } displayed ||
            !OrdinaryDisplay(patchText, true) || !OrdinaryDisplay(displayed, true) ||
            patchText.Contains('\r') || displayed.Contains('\r') || !displayed.EndsWith('\n') ||
            metadata.Field("files") is not { ValueKind: JsonValueKind.Array } files ||
            files.GetArrayLength() is < 1 or > 16)
            return null;

        var inputLines = patchText.Split('\n');
        var lines = displayed.Split('\n');
        if (inputLines.Length > TimelineToolOutput.MaximumLines || lines.Length > TimelineToolOutput.MaximumLines ||
            TimelineToolOutput.RetainTail(displayed) != displayed)
            return null;
        var source = inputLines[0] == "*** Begin Patch" ? 1 : 0;
        var wrapped = source == 1;
        var position = 0;
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        const string hunkStart = "@@ -0,0 +1,";
        foreach (var file in files.EnumerateArray())
        {
            if (!UniqueKnownFields(file, "type", "filePath") || SafeWireString(file.Field("type")) != "add" ||
                SafeWireString(file.Field("filePath")) is not { Length: > 1 and <= TimelineToolOutput.MaximumPathCharacters } path ||
                !path.StartsWith('/') || path.EndsWith('/') || !OrdinaryDisplay(path, false) ||
                path.Contains('\\') || path.Split('/').Skip(1).Any(segment => segment.Length == 0 || segment is "." or "..") ||
                !paths.Add(path))
                return null;
            // The captured simple-add input identifies a single literal basename.
            // Do not infer a checkout root or map nested/absolute input paths.
            var name = path[(path.LastIndexOf('/') + 1)..];
            if (!names.Add(name) || source >= inputLines.Length || inputLines[source++] != "*** Add File: " + name ||
                position + 4 >= lines.Length || lines[position++] != "Index: " + path ||
                lines[position++] != new string('=', 67) ||
                lines[position++] != "--- " + path || lines[position++] != "+++ " + path)
                return null;
            // Exact captured two-file add shape: a preceding nonempty add
            // followed by one canonical header-only final companion. A
            // complete empty source still has only its Add File header;
            // the existing final source/wrapper checks below reject any body.
            // Exactly one separator blank follows the previous hunk; the
            // provider's literal empty section ends in exactly two LF.
            // Neither a lone empty patch nor truncated/extra sections qualify.
            if (files.GetArrayLength() == 2 && paths.Count == 2 &&
                position >= 6 && lines[position - 5].Length == 0 && lines[position - 6].StartsWith('+') &&
                position == lines.Length - 2 && lines[position].Length == 0 &&
                lines[position + 1].Length == 0)
            {
                position = lines.Length;
                continue;
            }
            var hunk = lines[position++].AsSpan();
            if (!hunk.StartsWith(hunkStart, StringComparison.Ordinal) || !hunk.EndsWith(" @@", StringComparison.Ordinal) ||
                !CanonicalPositive(hunk[hunkStart.Length..^3], out var count) ||
                count > lines.Length - position || count > inputLines.Length - source)
                return null;
            for (var i = 0; i < count; i++)
            {
                // Require the observed metadata's entire literal body to match
                // the given simple add, but return only provider output.
                var body = lines[position++];
                if (!body.StartsWith('+') || inputLines[source++] != body) return null;
            }
            // The provider separates Index sections with literal empty lines.
            // Only trailing/separating empty lines may occur here.
            while (position < lines.Length && lines[position].Length == 0) position++;
        }
        if (wrapped && (source >= inputLines.Length || inputLines[source++] != "*** End Patch")) return null;
        if (source == inputLines.Length - 1 && inputLines[source].Length == 0) source++;
        return source == inputLines.Length && position == lines.Length ? displayed : null;
    }

    // Already-received native read text only. This is a passive, literal
    // projection, not a path reference, a tool invocation or a file read.
    private static string? ReadCompletedExcerpt(JsonElement part)
    {
        if (SafeWireString(part.Field("type")) != "tool" || part.Text("tool") != "read" ||
            !UniqueKnownFields(part, "id", "type", "tool", "state", "sessionID", "messageID", "callID", "metadata") ||
            part.Text("id") is not { Length: > 0 and <= 512 } id ||
            string.IsNullOrWhiteSpace(id) || !OrdinaryDisplay(id, false))
            return null;
        var state = part.Field("state");
        if (!UniqueKnownFields(state, "status", "title", "input", "output", "metadata", "time") ||
            state.Text("status") != "completed")
            return null;
        var input = state.Field("input");
        if (!UniqueKnownFields(input, "filePath") ||
            SafeWireString(input.Field("filePath")) is not { Length: > 1 and <= TimelineToolOutput.MaximumPathCharacters } path ||
            !path.StartsWith('/') || path.EndsWith('/') || !OrdinaryDisplay(path, false) ||
            path.Contains('\\') || path.Split('/').Skip(1).Any(x => x.Length == 0 || x is "." or "..") ||
            state.Field("output") is not { ValueKind: JsonValueKind.String } output ||
            output.GetRawText().Length > 6 * TimelineToolOutput.MaximumCharacters + 2 ||
            SafeWireString(output) is not { Length: > 0 and <= TimelineToolOutput.MaximumCharacters } text ||
            !OrdinaryDisplay(text, true))
            return null;

        // An exact small unnumbered TSV result is literal cell data, not a
        // numbered excerpt. Keep its numeric first column, tab and final LF.
        // This remains the same completed read's passive text: no file read,
        // file reference or inferred source line number.
        if (path.EndsWith(".tsv", StringComparison.Ordinal) &&
            path.Length - path.LastIndexOf('/') - 1 > 4 && IsLiteralTwoRowTsv(text))
            return text;

        // Never reinterpret a path or guess a range. A native headerless
        // read requires a canonical one-based run. A validated explicit
        // range starting at one (filePath-only input above) can use the
        // whole-read display for multiple body rows; one-line or later
        // starts keep the numbered wrapper.
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (normalized.Contains('\r')) return null;
        var lines = normalized.Split('\n');
        var prefix = "Read file " + path + ", lines ";
        if (lines.Length is < 2 or > TimelineToolOutput.MaximumLines) return null;
        if (!lines[0].StartsWith(prefix, StringComparison.Ordinal))
            return ReadHeaderlessExcerpt(lines);
        var range = lines[0].AsSpan(prefix.Length);
        var dash = range.IndexOf('-');
        if (dash <= 0 || !CanonicalPositive(range[..dash], out var first) ||
            !CanonicalPositive(range[(dash + 1)..], out var last) ||
            (long)last - first + 1 != lines.Length - 1)
            return null;
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i].AsSpan();
            var colon = line.IndexOf(':');
            if (colon <= 0 || !CanonicalPositive(line[..colon], out var number) ||
                number != (long)first + i - 1 || (colon + 1 < line.Length && line[colon + 1] != ' '))
                return null;
        }
        // Exact filePath-only input has no bounded offset or limit. The
        // explicit matching wrapper and all numbered rows were validated
        // above. Preserve the existing numbered fallback for single-line,
        // empty or later-starting excerpts; do not infer EOF or file access.
        return first == 1 && lines.Length >= 3 && ReadHeaderlessExcerpt(lines[1..]) is { } whole
            ? whole : normalized;
    }

    // Limit this addition to two LF-terminated rows, each with one tab,
    // a bounded decimal-text first cell and nonblank printable ASCII second
    // cell. No general TSV parsing, quoting, CR conversion or opaque output.
    private static bool IsLiteralTwoRowTsv(string text)
    {
        const int maxFirstCell = 10, maxSecondCell = 256;
        if (text.Length > 2 * (maxFirstCell + 1 + maxSecondCell + 1) || !text.EndsWith('\n'))
            return false;
        var firstEnd = text.IndexOf('\n');
        if (firstEnd <= 0 || firstEnd >= text.Length - 2 ||
            text.IndexOf('\n', firstEnd + 1) != text.Length - 1)
            return false;
        return Row(text.AsSpan(0, firstEnd)) && Row(text.AsSpan(firstEnd + 1, text.Length - firstEnd - 2));

        static bool Row(ReadOnlySpan<char> line)
        {
            var tab = line.IndexOf('\t');
            if (tab is < 1 or > maxFirstCell || line.Length - tab - 1 is < 1 or > maxSecondCell)
                return false;
            foreach (var ch in line[..tab])
                if (!char.IsAsciiDigit(ch)) return false;
            var value = line[(tab + 1)..];
            if (value.Trim(' ').IsEmpty) return false;
            foreach (var ch in value)
                if (ch is < ' ' or > '~') return false;
            return true;
        }
    }

    // Only called by the exact native completed read projection above.
    // Remove one literal separator space, preserving original indentation,
    // tab/blank lines and even text resembling a closing XML tag. Do not
    // guess a starting offset or interpret any body as markup.
    private static string? ReadHeaderlessExcerpt(string[] lines)
    {
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].AsSpan();
            var colon = line.IndexOf(':');
            if (colon <= 0 || !CanonicalPositive(line[..colon], out var number) || number != i + 1 ||
                (colon + 1 < line.Length && line[colon + 1] != ' '))
                return null;
            lines[i] = colon + 1 == line.Length ? "" : line[(colon + 2)..].ToString();
        }
        return lines.Any(line => line.Length > 0) ? string.Join('\n', lines) : null;
    }

    private static string? SafeWireString(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return null;
        try { return value.GetString(); }
        catch (InvalidOperationException) { return null; } // Invalid escaped surrogate.
    }

    private static bool CanonicalPositive(ReadOnlySpan<char> value, out int number)
    {
        number = 0;
        if (value.Length is < 1 or > 10 || value[0] == '0') return false;
        foreach (var c in value)
            if (c is < '0' or > '9') return false;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0;
    }

    private static bool UniqueKnownFields(JsonElement value, params string[] known)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var item in value.EnumerateObject())
            {
                var name = item.Name;
                if (!known.Contains(name, StringComparer.Ordinal) || !seen.Add(name)) return false;
            }
            return true;
        }
        catch (InvalidOperationException) { return false; } // Invalid escaped property name.
    }

    private static bool OrdinaryDisplay(string value, bool multiline)
    {
        var span = value.AsSpan();
        while (!span.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(span, out var rune, out var consumed) != System.Buffers.OperationStatus.Done ||
                rune.Value == 0xfffd) return false;
            var kind = Rune.GetUnicodeCategory(rune);
            if (kind is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                if (!multiline || rune.Value is not ('\t' or '\r' or '\n')) return false;
            }
            span = span[consumed..];
        }
        return true;
    }

    public static async IAsyncEnumerable<ProviderStreamEvent> ExecuteAsync(ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct, HttpClient? client = null,
        int maximumNativeSessionLength = 160, bool requireSessionDirectory = false, string? ownedQuestionAttachmentRoot = null)
    {
        if (request.IsDelegated || request.InteractionMode == InteractionMode.Plan || request.Launch?.Remote is not null ||
            request.RuntimeMode is RuntimeMode.ApprovalRequired or RuntimeMode.AutoAcceptEdits ||
            request.Configuration?.RemoteHost is { Length: > 0 } || request.Configuration?.LaunchArguments is { Length: > 0 })
        {
            yield return new(ProviderStreamEventKind.Error, "OpenCode 服务器连接只支持原生权限策略下的普通会话，所选权限或连接方式不可用。");
            yield break;
        }
        if (!Uri.TryCreate(request.Configuration?.ServerUrl, UriKind.Absolute, out var url) ||
            url.Scheme is not ("http" or "https") || url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0)
            throw new InvalidOperationException("OpenCode 服务器地址无效。");

        using var scopedClient = client is null ? ProviderSetup.CreateOpenCodeServerClient(request.Configuration, url) : null;
        client ??= scopedClient ?? Client;
        var password = request.Launch?.Environment.GetValueOrDefault("OPENCODE_SERVER_PASSWORD") ?? "";
        ct.ThrowIfCancellationRequested();
        yield return new(ProviderStreamEventKind.StartupPhase, "connecting");
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(ct);
        setup.CancelAfter(TimeSpan.FromSeconds(30));
        string sessionId;
        if (request.ResumeSessionId is { } original)
        {
            if (!ProviderSessionCheckpoint.IsNativeSessionId(original))
                throw new InvalidOperationException("OpenCode 原会话标识无效，未发送消息。");
            using var lookup = Request(HttpMethod.Get, "/session/" + Uri.EscapeDataString(original));
            using var response = await client.SendAsync(lookup, setup.Token);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException("OpenCode 原会话不可用，未发送消息，也未新建会话。");
            var originalSession = Parse(await response.Content.ReadAsStringAsync(setup.Token));
            if (originalSession.Text("id") != original ||
                originalSession.Text("directory") is not { } directory ||
                !string.Equals(Path.TrimEndingDirectorySeparator(directory),
                    Path.TrimEndingDirectorySeparator(request.WorkingDirectory), StringComparison.Ordinal))
                throw new InvalidOperationException("OpenCode 原会话或工作目录不匹配，未发送消息。");
            sessionId = original;
        }
        else
        {
            var session = await PostAsync("/session", "{}", setup.Token);
            sessionId = session.Text("id") ?? throw new InvalidOperationException("OpenCode 未返回会话 ID。");
            if (!ProviderSessionCheckpoint.IsNativeSessionId(sessionId) || sessionId.Length > maximumNativeSessionLength)
                throw new InvalidOperationException("OpenCode 返回了无效会话 ID，未发送消息。");
            if (requireSessionDirectory && (session.Text("directory") is not { } directory ||
                !string.Equals(Path.TrimEndingDirectorySeparator(directory),
                    Path.TrimEndingDirectorySeparator(request.WorkingDirectory), StringComparison.Ordinal)))
                throw new InvalidOperationException("OpenCode 新会话的工作目录不匹配，未发送消息。");
        }
        var route = "/session/" + Uri.EscapeDataString(sessionId);
        using var subscribe = Request(HttpMethod.Get, "/event");
        subscribe.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var events = await client.SendAsync(subscribe, HttpCompletionOption.ResponseHeadersRead, setup.Token);
        if (!events.IsSuccessStatusCode || !OpenCodeResponsePayloads.IsEventStream(events.Content))
            throw new InvalidOperationException("OpenCode 服务器未提供工具审批事件流。");
        await using var reader = await OpenCodeResponsePayloads.OpenEventStreamAsync(events.Content, setup.Token);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = lifetime.Token;
        var questions = new OpenCodeQuestions(sessionId);
        await using var output = new ProviderLineReader(reader.ReadAsync, token, (line, approvals) =>
        {
            ObserveReply(line, sessionId, approvals);
            questions.Observe(line);
        });
        var input = await BuildInputAsync(request, requireSessionDirectory && url.IsLoopback, ct);
        yield return new(ProviderStreamEventKind.PermissionNotice, "OpenCode 会显示服务器提交的工具审批。工具和自动许可范围由服务器策略决定。");

        questions.StartTurn();
        var turn = PostAsync(route + (request.Command is null ? "/message" : "/command"), input, token);
        var completed = false;
        try
        {
            yield return new(ProviderStreamEventKind.SessionIdentity, sessionId);
            while (!turn.IsCompleted)
            {
                var read = output.ReadAsync(token).AsTask();
                if (await Task.WhenAny(turn, read) == turn) break;
                if (await read is not { } line)
                    throw new IOException("OpenCode 审批事件流已断开，会话已停止。");
                var frame = ReadEvent(line);
                var data = frame.Field("properties");
                if (data.Text("sessionID") != sessionId) continue;
                switch (frame.Text("type"))
                {
                    case "permission.asked" when data.Text("id") is { Length: > 0 } id:
                    {
                        var tool = data.Text("permission") ?? "OpenCode tool";
                        var details = string.Join("\n", new[] { data.Field("patterns").Describe(), data.Field("metadata").Describe() }
                            .Where(text => !string.IsNullOrWhiteSpace(text)));
                        var approval = output.Approvals.Begin(id, tool, details);
                        if (approval is null) break;
                        yield return new(ProviderStreamEventKind.ApprovalRequired, "", Approval: approval);
                        var waiting = approval.WaitAsync();
                        if (await Task.WhenAny(turn, waiting) == turn) approval.Cancel();
                        var decision = await waiting;
                        if (!output.Approvals.CanReply(id) || turn.IsCompleted)
                            decision = ProviderApprovalDecision.Cancelled;
                        var allowed = decision == ProviderApprovalDecision.AllowOnce;
                        if (!turn.IsCompleted && (output.Approvals.CanReply(id) || output.Disconnected.IsCancellationRequested))
                        {
                            using var reply = allowed ? CancellationTokenSource.CreateLinkedTokenSource(output.Disconnected) : new CancellationTokenSource();
                            reply.CancelAfter(TimeSpan.FromSeconds(5));
                            await PostAsync("/permission/" + Uri.EscapeDataString(id) + "/reply", allowed ? "{\"reply\":\"once\"}" : "{\"reply\":\"reject\"}", reply.Token);
                        }
                        if (output.Disconnected.IsCancellationRequested)
                            throw new IOException("OpenCode 审批事件流已断开，会话已停止。");
                        yield return new(ProviderStreamEventKind.ApprovalResolved, "", Approval: approval);
                        break;
                    }
                    case "question.asked" when ProviderSessionCheckpoint.IsNativeSessionId(data.Text("id")):
                    {
                        var questionId = data.Text("id")!;
                        if (!questions.TryClaim(questionId)) break;
                        var questionRoute = "/question/" + Uri.EscapeDataString(questionId);
                        if (!ProviderUserQuestion.TryParseOpenCode(questionId, data, out var question, ownedQuestionAttachmentRoot))
                        {
                            if (questions.CanReply(questionId) && !turn.IsCompleted)
                            {
                                using var reject = CancellationTokenSource.CreateLinkedTokenSource(output.Disconnected);
                                reject.CancelAfter(TimeSpan.FromSeconds(5));
                                await ReplyToQuestionAsync(questionRoute + "/reject", "{}", reject.Token);
                            }
                            yield return new(ProviderStreamEventKind.UserQuestionUnavailable, "unsupported");
                            break;
                        }
                        if (!questions.TryActivate(questionId, question!)) break;
                        using var wait = CancellationTokenSource.CreateLinkedTokenSource(output.Disconnected);
                        wait.CancelAfter(TimeSpan.FromMinutes(5));
                        using var retire = wait.Token.Register(question!.Retire);
                        try
                        {
                            if (question.IsPending)
                                yield return new(ProviderStreamEventKind.UserQuestionRequired, "", UserQuestion: question);
                            var waiting = question.TakeAnswerAsync(CancellationToken.None);
                            if (await Task.WhenAny(turn, waiting) == turn) question.Retire();
                            var answer = await waiting;
                            var replied = false;
                            if (questions.CanReply(questionId) && !turn.IsCompleted && !output.Disconnected.IsCancellationRequested)
                            {
                                using var send = CancellationTokenSource.CreateLinkedTokenSource(output.Disconnected);
                                send.CancelAfter(TimeSpan.FromSeconds(5));
                                if (answer is null)
                                    replied = await ReplyToQuestionAsync(questionRoute + "/reject", "{}", send.Token);
                                else if (question.TryBeginOpenCodeDelivery())
                                {
                                    try
                                    {
                                        replied = await ReplyToQuestionAsync(questionRoute + "/reply", answer, send.Token);
                                        if (!replied) question.DiscardUnacceptedOpenCodeAttachments();
                                    }
                                    finally { question.ClearOpenCodeAttachmentMetadata(); }
                                }
                            }
                            yield return new(ProviderStreamEventKind.UserQuestionResolved, replied ? "" : "retired", UserQuestion: question);
                        }
                        finally { questions.Retire(question); }
                        if (output.Disconnected.IsCancellationRequested && !turn.IsCompleted)
                            throw new IOException("OpenCode 审批事件流已断开，会话已停止。");
                        break;
                    }
                    case "message.part.updated" when data.Field("part").Text("type") == "tool":
                        yield return ProjectToolActivity(data.Field("part"));
                        break;
                }
            }
            var result = await turn;
            if (result.Field("parts") is { ValueKind: JsonValueKind.Array } parts)
                foreach (var part in parts.EnumerateArray())
                    if (part.Text("type") == "text" && part.Text("text") is { } text)
                        yield return new(ProviderStreamEventKind.TextDelta, text);
            completed = true;
            yield return result.Field("info").Field("error") is { ValueKind: JsonValueKind.Object } error
                ? OpenCodeTerminalFailure(error, DateTimeOffset.UtcNow)
                : new(ProviderStreamEventKind.Completed, "");
        }
        finally
        {
            lifetime.Cancel();
            if (!completed)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { await PostAsync(route + "/abort", "{}", cleanup.Token); }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException) { }
                try { await turn; }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException) { }
            }
        }

        HttpRequestMessage Request(HttpMethod method, string path)
        {
            // Keep credentials on the configured server. OpenCode's directory parameter selects the workspace.
            var target = url.AbsoluteUri.TrimEnd('/') + path + "?directory=" + Uri.EscapeDataString(request.WorkingDirectory);
            var message = new HttpRequestMessage(method, target);
            if (password.Length > 0)
                message.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password)));
            return message;
        }

        async Task<bool> ReplyToQuestionAsync(string path, string body, CancellationToken cancellation)
        {
            using var message = Request(HttpMethod.Post, path);
            message.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(message, cancellation);
            // The server is authoritative if another UI retires the question just as we send.
            // Treat its not-found response as settled; never retry an answer.
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return false;
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"OpenCode 服务器拒绝问答请求（HTTP {(int)response.StatusCode}）。");
            return true;
        }

        async Task<JsonElement> PostAsync(string path, string body, CancellationToken cancellation)
        {
            using var message = Request(HttpMethod.Post, path);
            message.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(message, cancellation);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"OpenCode 服务器拒绝协议请求（HTTP {(int)response.StatusCode}）。");
            return await OpenCodeResponsePayloads.ReadJsonAsync(response.Content, cancellation);
        }
    }

    private static readonly Regex OpenCodeClaudeLimit = new(
        @"\AYou've hit your [^\n·]*\blimit\b",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex OpenCodeClaudeReset = new(
        @"\bResets at (\d{4}-\d\d-\d\dT[\d:.]+Z)\.?\s*\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static ProviderStreamEvent OpenCodeTerminalFailure(JsonElement error, DateTimeOffset now)
    {
        var data = error.Field("data");
        var detail = data.Text("message") ?? error.Text("message") ?? "OpenCode 未正常完成轮次。";
        var message = detail.Length > 4096 ? detail[..4096] : detail;
        var statusField = data.Field("statusCode");
        if (statusField.ValueKind == JsonValueKind.Undefined) statusField = error.Field("status");
        var status = statusField.ValueKind == JsonValueKind.Number && statusField.TryGetInt32(out var code)
            ? code : (int?)null;
        // Legacy OpenCode returns APIError + HTTP 429. Its retry/backoff signals are not terminal.
        // In the newer protocol, HTTP 402 means depleted balance, not a resetting usage window.
        var claude = OpenCodeClaudeLimit.IsMatch(message);
        var limited = status != 402 &&
            (error.Text("name") == "APIError" && status == 429 ||
             error.Text("type") is "provider.quota" or "provider.rate-limit" ||
             claude);
        DateTimeOffset? reset = null;
        if (limited && claude && detail.Length <= 4096)
        {
            var match = OpenCodeClaudeReset.Match(message);
            if (match.Success &&
                DateTimeOffset.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) &&
                time > now)
                reset = time.ToUniversalTime();
        }
        return new(ProviderStreamEventKind.Error, message, UsageLimit: limited ? new ProviderUsageLimit(reset) : null);
    }

    private static JsonElement ReadEvent(string payload) => Parse(payload);

    private static void ObserveReply(string line, string sessionId, ProviderApprovals approvals)
    {
        if (!line.Contains("permission.replied", StringComparison.Ordinal)) return;
        var frame = ReadEvent(line);
        var data = frame.Field("properties");
        if (frame.Text("type") == "permission.replied" && data.Text("sessionID") == sessionId && data.Text("requestID") is { } id)
            approvals.Cancel(id);
    }

    private sealed class OpenCodeQuestions(string sessionId)
    {
        private readonly Lock _sync = new();
        private readonly HashSet<string> _claimed = new(StringComparer.Ordinal);
        private readonly HashSet<string> _settled = new(StringComparer.Ordinal);
        private ProviderUserQuestion? _active;
        private bool _started;

        internal void StartTurn()
        {
            lock (_sync) _started = true;
        }

        internal bool TryClaim(string id)
        {
            lock (_sync)
            {
                if (_claimed.Count >= 4096) throw new IOException("Too many OpenCode question requests.");
                return !_settled.Contains(id) && _claimed.Add(id);
            }
        }

        internal bool TryActivate(string id, ProviderUserQuestion question)
        {
            lock (_sync)
            {
                if (_settled.Contains(id)) return false;
                _active = question;
                return true;
            }
        }

        internal bool CanReply(string id)
        {
            lock (_sync) return !_settled.Contains(id);
        }

        internal void Retire(ProviderUserQuestion question)
        {
            lock (_sync)
            {
                question.Retire();
                if (ReferenceEquals(_active, question)) _active = null;
            }
        }

        internal void Observe(string line)
        {
            if (!line.Contains("question.", StringComparison.Ordinal)) return;
            var frame = ReadEvent(line);
            var type = frame.Text("type");
            var data = frame.Field("properties");
            if (data.Text("sessionID") != sessionId) return;
            var id = type == "question.asked" ? data.Text("id") : data.Text("requestID");
            if (!ProviderSessionCheckpoint.IsNativeSessionId(id)) return;
            lock (_sync)
            {
                // The SSE subscription exists before dispatch. Never display a
                // question already observed while setting up a continued session.
                if (type == "question.asked" ? _started : type is not ("question.replied" or "question.rejected"))
                    return;
                if (_settled.Count >= 4096) throw new IOException("Too many OpenCode question resolutions.");
                _settled.Add(id!);
                if (_active is { } active && active.WireId == id) active.Retire();
            }
        }
    }

    private const int MaximumNativeAttachmentBytes = 20 * 1024 * 1024;

    private static async Task<string> BuildInputAsync(ProviderTurnRequest request, bool ownedLocalServer, CancellationToken ct)
    {
        var files = new List<string>();
        var pathOnly = new List<MessageAttachment>();
        foreach (var file in request.Attachments ?? [])
        {
            ct.ThrowIfCancellationRequested();
            var mime = file.MimeType.Trim().ToLowerInvariant();
            var raster = mime is "image/png" or "image/jpeg" or "image/gif" or "image/webp";
            if (!raster && mime is not ("text/plain" or "application/pdf"))
            {
                pathOnly.Add(file);
                continue;
            }
            var bytes = await ReadNativeAttachmentAsync(file.FilePath, ct);
            if (bytes is null)
            {
                pathOnly.Add(file);
                continue;
            }
            if (raster) mime = DetectNativeRasterMime(bytes) ?? mime;
            var data = Convert.ToBase64String(bytes);
            files.Add("{\"type\":\"file\",\"mime\":" + Quote(mime) + ",\"filename\":" + Quote(Path.GetFileName(file.Name)) +
                ",\"url\":" + Quote("data:" + mime + ";base64," + data) + "}");
        }
        var model = request.Selection.ModelId.Split('/', 2);
        var modelField = model.Length != 2 ? "" : request.Command is not null ? ",\"model\":" + Quote(request.Selection.ModelId)
            : ",\"model\":{\"providerID\":" + Quote(model[0]) + ",\"modelID\":" + Quote(model[1]) + "}";
        if (request.Command is { } command)
        {
            var arguments = request.CommandArguments ?? "";
            if (ownedLocalServer) arguments = ProviderAttachmentInput.WithFilePaths(arguments, pathOnly);
            return "{\"command\":" + Quote(command) + ",\"arguments\":" + Quote(arguments) +
                ",\"parts\":[" + string.Join(',', files) + "]" + modelField + "}";
        }
        var prompt = ownedLocalServer ? ProviderAttachmentInput.WithFilePaths(request.Prompt, pathOnly) : request.Prompt;
        if (prompt.Length > 0) files.Insert(0, "{\"type\":\"text\",\"text\":" + Quote(prompt) + "}");
        return "{\"parts\":[" + string.Join(',', files) + "]" + modelField + "}";
    }

    private static async Task<byte[]?> ReadNativeAttachmentAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (!stream.CanSeek) return null;
            var length = stream.Length;
            if (length > MaximumNativeAttachmentBytes) return null;
            var bytes = new byte[(int)length];
            await stream.ReadExactlyAsync(bytes, ct);
            var sentinel = new byte[1];
            if (await stream.ReadAsync(sentinel, ct) != 0) return null; // grew while being read
            return bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? DetectNativeRasterMime(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "image/png";
        if (data.StartsWith(new byte[] { 255, 216, 255 })) return "image/jpeg";
        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8)) return "image/gif";
        return data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8) ? "image/webp" : null;
    }
}
