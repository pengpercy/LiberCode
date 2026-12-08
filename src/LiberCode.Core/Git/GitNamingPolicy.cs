// Adapted from T3 Code packages/shared/src/git.ts at 15a3ce8.
/*
MIT License

Copyright (c) 2026 T3 Tools Inc.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LiberCode.Core.Git;

/// <summary>Branch suggestions and classifications, not worktree ownership or validation for Git mutation.</summary>
public static partial class GitNamingPolicy
{
    public static bool IsTemporaryT3WorktreeBranch(string reference) => TemporaryBranch().IsMatch(reference.Trim().ToLowerInvariant());

    [GeneratedRegex(@"^(?:t3[-/][0-9a-f]{8}|t3code(?:[-/][0-9a-f]{8}|/[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}))$")]
    private static partial Regex TemporaryBranch();

    [GeneratedRegex("[^a-z0-9/_-]+")]
    private static partial Regex InvalidFragment();
    [GeneratedRegex("[^a-zA-Z0-9_-]+")]
    private static partial Regex InvalidPrefix();
    [GeneratedRegex("-+")]
    private static partial Regex Dashes();
    [GeneratedRegex("/+")]
    private static partial Regex Slashes();

    private static string SanitizeFragment(string raw)
    {
        var folded = new StringBuilder(raw.Length);
        foreach (var c in raw.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && c is not ('\'' or '"' or '`'))
                folded.Append(c);
        var fragment = Slashes().Replace(InvalidFragment().Replace(folded.ToString().Trim().ToLowerInvariant()
            .Trim('.', '/', '_', '-'), "-"), "/");
        fragment = Dashes().Replace(fragment, "-").Trim('.', '/', '_', '-');
        if (fragment.Length > 64) fragment = fragment[..64].TrimEnd('.', '/', '_', '-');
        return fragment.Length > 0 ? fragment : "update";
    }

    public static string SanitizeFeatureBranchName(string raw)
    {
        var fragment = SanitizeFragment(raw);
        return fragment.Contains('/') ? fragment : "feature/" + fragment;
    }

    public static string FormatGeneratedBranchName(string raw, string? mode = null, string? prefix = null)
    {
        if (mode == "custom") return raw.Trim();
        var fragment = SanitizeFragment(raw);
        if (mode != "static" || string.IsNullOrEmpty(prefix)) return fragment;
        var validPrefix = string.Join('/', prefix.Split('/').Select(value =>
            Dashes().Replace(InvalidPrefix().Replace(value, "-"), "-").Trim('-')).Where(value => value.Length > 0));
        return validPrefix.Length > 0 ? validPrefix + "/" + fragment : fragment;
    }

    public static string ResolveAutoFeatureBranchName(IEnumerable<string> existingBranches, string? preferredBranch = null)
    {
        var occupied = existingBranches.Select(name => name.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var parentPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in occupied)
            for (var start = name.IndexOf('/'); start >= 0; start = name.IndexOf('/', start + 1))
                parentPaths.Add(name[..start]);
        var desired = SanitizeFeatureBranchName(string.IsNullOrWhiteSpace(preferredBranch) ? "feature/update" : preferredBranch);
        var parts = desired.Split('/');
        var resolved = "";
        for (var i = 0; i < parts.Length; i++)
        {
            var root = resolved.Length == 0 ? parts[i] : resolved + "/" + parts[i];
            var candidate = root;
            for (var suffix = 2; occupied.Contains(candidate) || (i == parts.Length - 1 && parentPaths.Contains(candidate)); suffix++)
                candidate = root + "-" + suffix.ToString(CultureInfo.InvariantCulture);
            resolved = candidate;
        }
        return resolved;
    }
}
