using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LiberCode.Providers;

internal sealed class ClaudeSteerSkills(string projectRoot, string profileRoot, string[] extraRoots, string[] settings)
{
    internal static ClaudeSteerSkills? TryCreateScope(ProcessStartInfo launch)
    {
        if (!Path.IsPathFullyQualified(launch.FileName) || !Path.IsPathFullyQualified(launch.WorkingDirectory))
            return null;
        launch.Environment.TryGetValue("CLAUDE_CONFIG_DIR", out var configured);
        if (new[] { "CLAUDE_CODE_PLUGIN_DIRS", "CLAUDE_CODE_PLUGIN_CACHE_DIR" }.Any(key =>
            launch.Environment.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))) return null;
        launch.Environment.TryGetValue(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME", out var home);
        try
        {
            if (string.IsNullOrWhiteSpace(configured) && (home is null || !Path.IsPathFullyQualified(home)))
                return null;
            var project = Path.Combine(launch.WorkingDirectory, ".claude");
            var profile = string.IsNullOrWhiteSpace(configured) ? Path.Combine(home!, ".claude")
                : Path.GetFullPath(configured, launch.WorkingDirectory);
            var extra = new List<string> { Path.Combine(profile, "plugins"), Path.Combine(profile, "skills", "synced") };
            var settings = new List<string>
            {
                Path.Combine(profile, "settings.json"),
                Path.Combine(project, "settings.json"),
                Path.Combine(project, "settings.local.json")
            };
            for (var parent = Directory.GetParent(launch.WorkingDirectory); parent is not null; parent = parent.Parent)
                settings.Add(Path.Combine(parent.FullName, ".claude", "settings.local.json"));
            if (OperatingSystem.IsWindows())
            {
                foreach (var key in new[] { "ProgramFiles", "ProgramData" })
                    if (launch.Environment.TryGetValue(key, out var folder) && folder is not null && Path.IsPathFullyQualified(folder))
                        extra.Add(Path.Combine(folder, "ClaudeCode"));
            }
            else extra.Add(OperatingSystem.IsMacOS() ? "/Library/Application Support/ClaudeCode" : "/etc/claude-code");
            return new(Path.Combine(project, "skills"), Path.Combine(profile, "skills"), extra.ToArray(), settings.ToArray());
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    // Read only bounded local metadata; missing roots are empty, unreadable or capped catalogs are unknown.
    internal HashSet<string>? Read(CancellationToken cancellationToken)
    {
        try
        {
            if (extraRoots.Any(Exists) || settings.Any(ChangesCatalog)) return null;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in new[] { profileRoot, projectRoot }.Distinct(StringComparer.Ordinal))
        {
            try
            {
                var count = 0;
                foreach (var directory in Directory.EnumerateDirectories(root))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++count > 250) return null;
                    var name = Path.GetFileName(directory).Trim();
                    if (name.Length == 0 || Reserved(name)) continue;
                    try
                    {
                        var file = Path.Combine(directory, "SKILL.md");
                        if (!IsNonEmptyRegularFile(file)) return null;
                        using var reader = File.OpenText(file);
                        var header = new char[ProviderSetup.ComposerSkillHeaderLimit];
                        var length = reader.ReadBlock(header, 0, header.Length);
                        var fields = ProviderSetup.ReadComposerSkillHeader(new(header, 0, length),
                            requireClosed: true, atEnd: length < header.Length);
                        if (fields is null)
                        {
                            if (length == header.Length) return null;
                            if (new string(header, 0, length).Split('\n', 2)[0].Trim() != "---" && seen.Add(name))
                                names.Add(name);
                            continue;
                        }
                        if (Reserved(Field("name:")) || !seen.Add(name) || Field("user-invocable:") == "false") continue;
                        names.Add(name);

                        string Field(string key) => fields.FirstOrDefault(line => line.StartsWith(key, StringComparison.Ordinal))
                            ?[key.Length..].Trim().Trim('"', '\'') ?? "";
                    }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                }
            }
            catch (DirectoryNotFoundException) { }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }
        return names;
    }

    private static bool Reserved(string name) => name.Equals("anthropic-skills", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("anthropic-skills:", StringComparison.OrdinalIgnoreCase);

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool IsNonEmptyRegularFile(string path)
    {
        var info = new FileInfo(path);
        return (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) == 0 &&
            info.Length > 0;
    }

    // Ordinary permissions do not change discovery. Keep the old refusal when a
    // local setting can change the catalog and the exact set cannot be established here.
    private static bool ChangesCatalog(string path)
    {
        try
        {
            if (!IsNonEmptyRegularFile(path)) return true;
            using var file = File.OpenRead(path);
            const int maxBytes = 64 * 1024;
            var length = file.Length;
            if (length > maxBytes) return true;
            var bytes = new byte[(int)length];
            if (file.ReadAtLeast(bytes, bytes.Length, false) != bytes.Length || file.ReadByte() != -1)
                return true;
            var start = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xef, 0xbb, 0xbf]) ? 3 : 0;
            using var json = JsonDocument.Parse(bytes.AsMemory(start), new()
            {
                CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 32
            });
            if (json.RootElement.ValueKind != JsonValueKind.Object) return true;
            var hasPermissions = false;
            foreach (var property in json.RootElement.EnumerateObject())
            {
                if (hasPermissions || !property.NameEquals("permissions") || property.Value.ValueKind != JsonValueKind.Object)
                    return true;
                hasPermissions = true;
            }
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (JsonException) { return true; }
    }

    internal static IEnumerable<string> Mentions(string text)
    {
        for (var cursor = 0; cursor < text.Length;)
        {
            var start = cursor;
            while (cursor < text.Length && !IsTokenSpace(text[cursor])) cursor++;
            if (cursor > start && Rune.TryGetRuneAt(text, start, out var prefix) &&
                Rune.GetUnicodeCategory(prefix) == UnicodeCategory.CurrencySymbol)
            {
                var nameStart = start + prefix.Utf16SequenceLength;
                if (nameStart < cursor && char.IsAsciiLetterOrDigit(text[nameStart]))
                {
                    var length = cursor - nameStart;
                    var name = text.Substring(nameStart, length);
                    if (name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is ':' or '_' or '-') &&
                        name.Any(char.IsAsciiLetter) && !Price(name))
                        yield return name;
                }
            }
            if (cursor < text.Length) cursor++;
        }
    }

    private static bool IsTokenSpace(char ch) => ch == '\uFEFF' || (char.IsWhiteSpace(ch) && ch != '\u0085');

    private static bool Price(string name)
    {
        if (!char.IsAsciiDigit(name[0])) return false;
        var index = 1;
        while (index < name.Length && (char.IsAsciiDigit(name[index]) || name[index] == '_')) index++;
        if (index == name.Length - 1 && name[index] is 'k' or 'K' or 'm' or 'M' or 'b' or 'B' or 't' or 'T') return true;
        return index + 1 < name.Length && name[index] is 'e' or 'E' && name[(index + 1)..].All(char.IsAsciiDigit);
    }
}
