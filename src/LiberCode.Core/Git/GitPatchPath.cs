using System.Text;

namespace LiberCode.Core.Git;

/// <summary>Git patch header filename codec. Separate from the bytes passed back to Git.</summary>
internal static class GitPatchPath
{
    internal static string Quote(string path)
    {
        StringBuilder? output = null;
        for (var index = 0; index < path.Length; index++)
        {
            var character = path[index];
            var escape = character switch
            {
                '"' => "\\\"", '\\' => "\\\\", '\a' => "\\a", '\b' => "\\b",
                '\t' => "\\t", '\n' => "\\n", '\v' => "\\v", '\f' => "\\f", '\r' => "\\r",
                < ' ' or '\u007f' => "\\" + Convert.ToString(character, 8).PadLeft(3, '0'),
                _ => null
            };
            if (escape is null) output?.Append(character);
            else
            {
                output ??= new StringBuilder(path.Length + 4).Append('"').Append(path.AsSpan(0, index));
                output.Append(escape);
            }
        }
        return output is null ? path : output.Append('"').ToString();
    }

    internal static string Unquote(string token)
    {
        var body = token.Length >= 2 && token[0] == '"' && token[^1] == '"' ? token[1..^1] : token;
        if (!body.Contains('\\')) return body;

        // Git C-quotes UTF-8 bytes, not UTF-16 characters. Decode escaped
        // and literal runs together so Unicode names and surrogate pairs survive.
        using var bytes = new MemoryStream();
        var literal = new StringBuilder();
        for (var index = 0; index < body.Length; index++)
        {
            var character = body[index];
            if (character != '\\' || index + 1 == body.Length)
            {
                literal.Append(character);
                continue;
            }
            character = body[++index];
            var named = character switch
            {
                '"' => '"', '\\' => '\\', 'a' => '\a', 'b' => '\b', 't' => '\t',
                'n' => '\n', 'v' => '\v', 'f' => '\f', 'r' => '\r', _ => -1
            };
            if (named >= 0)
            {
                Flush();
                bytes.WriteByte((byte)named);
            }
            else if (index + 2 < body.Length && IsOctal(character) && IsOctal(body[index + 1]) && IsOctal(body[index + 2]))
            {
                Flush();
                var octal = ((character - '0') << 6) | ((body[index + 1] - '0') << 3) | (body[index + 2] - '0');
                bytes.WriteByte(unchecked((byte)octal));
                index += 2;
            }
            else literal.Append(character);
        }
        Flush();
        return Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);

        void Flush()
        {
            if (literal.Length == 0) return;
            bytes.Write(Encoding.UTF8.GetBytes(literal.ToString()));
            literal.Clear();
        }
    }

    internal static string ForDisplay(string token)
    {
        if (token.Length < 2 || token[0] != '"' || token[^1] != '"') return token;
        // In a malformed patch, preserve what the source actually said rather
        // than displaying a different plausible filename in the inspector.
        for (var index = 1; index < token.Length - 1; index++)
        {
            if (token[index] == '"' || char.IsControl(token[index])) return token;
            if (token[index] != '\\') continue;
            if (++index >= token.Length - 1) return token;
            if (token[index] is '"' or '\\' or 'a' or 'b' or 't' or 'n' or 'v' or 'f' or 'r') continue;
            if (index + 2 >= token.Length - 1 || token[index] is < '0' or > '3' ||
                !IsOctal(token[index + 1]) || !IsOctal(token[index + 2])) return token;
            index += 2;
        }
        var decoded = Unquote(token);
        // Keep terminal controls visible in the inspector while the codec
        // can still recover the actual filename for non-display callers.
        return decoded.Any(char.IsControl) || decoded.Contains('\uFFFD') ? token : decoded;
    }

    internal static string? TryReadRepeatedPath(string pair)
    {
        // These are non-rename records: Git repeats the same path with only
        // the a/ and b/ side differing. Splitting in the middle preserves real
        // spaces (including " b/") and Git's escapes for control characters.
        int middle = pair.Length / 2;
        if (pair.Length % 2 == 0 || pair[middle] != ' ') return null;
        var left = pair[..middle];
        var right = pair[(middle + 1)..];
        if (left.StartsWith("a/", StringComparison.Ordinal) && right.StartsWith("b/", StringComparison.Ordinal) &&
            left.AsSpan(2).SequenceEqual(right.AsSpan(2)))
            return right[2..];
        if (left.StartsWith("\"a/", StringComparison.Ordinal) && right.StartsWith("\"b/", StringComparison.Ordinal) &&
            left.AsSpan(3).SequenceEqual(right.AsSpan(3)))
            return GitPatchPath.ForDisplay("\"" + right[3..]);
        return null;
    }

    private static bool IsOctal(char value) => value is >= '0' and <= '7';
}
