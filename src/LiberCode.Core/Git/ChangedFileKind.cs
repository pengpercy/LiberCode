// Adapted from T3 Code packages/shared/src/changedFileKind.ts at 15a3ce8.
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
using System.Text.RegularExpressions;

namespace LiberCode.Core.Git;

public enum ChangedFileKind { Code, Tests, Mocks, Generated, Docs }

/// <summary>Classifies Git's repository-relative display paths, not filesystem or authorization paths.</summary>
public static partial class ChangedFileClassifier
{
    private static readonly HashSet<string> GeneratedFiles = new(
        ("bun.lock bun.lockb cargo.lock composer.lock deno.lock flake.lock gemfile.lock go.sum " +
        "gradle.lockfile mix.lock npm-shrinkwrap.json package-lock.json packages.lock.json pipfile.lock " +
        "pnpm-lock.yaml podfile.lock poetry.lock pubspec.lock uv.lock yarn.lock").Split(' '), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> GeneratedDirs = new(["__generated__", "_generated", "generated"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> MockDirs = new(
        ["__fixtures__", "__mocks__", "__snapshots__", "fakes", "fixture", "fixtures", "mock", "mocks", "stubs", "testdata"],
        StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> TestDirs = new(
        ["__tests__", "__test__", "cypress", "e2e", "evals", "spec", "specs", "test", "tests"],
        StringComparer.OrdinalIgnoreCase);

    public static ChangedFileKind Classify(string path)
    {
        // Git's path separator is '/', even when classifying a path on Windows.
        var parts = path.Split('/');
        var name = parts[^1];
        var dirs = parts.Take(parts.Length - 1);
        if (GeneratedFiles.Contains(name) || GeneratedName().IsMatch(name) || dirs.Any(GeneratedDirs.Contains)) return ChangedFileKind.Generated;
        if (MockName().IsMatch(name) || MockPrefix().IsMatch(name) || dirs.Any(MockDirs.Contains)) return ChangedFileKind.Mocks;
        if (TestName().IsMatch(name) || ClassTestName().IsMatch(name) || dirs.Any(TestDirs.Contains)) return ChangedFileKind.Tests;
        return DocsName().IsMatch(name) && !NotDocsName().IsMatch(name) ? ChangedFileKind.Docs : ChangedFileKind.Code;
    }

    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"(\.generated\.|\.gen\.|\.g\.dart\z|\.pb\.go\z|_pb2(_grpc)?\.py\z|\.pb\.(cc|h)\z|\.min\.(js|css)\z|\.([cm]?js|jsx|d\.[cm]?ts|css)\.map\z)", IgnoreCase)]
    private static partial Regex GeneratedName();
    [GeneratedRegex(@"(\.snap\z|\.(mocks?|fixtures?|stubs?|fakes?)\.[^.]+\z)", IgnoreCase)]
    private static partial Regex MockName();
    [GeneratedRegex(@"^([Mm]ocks?|[Ff]ixtures?|[Ss]tubs?|[Ff]akes?)([-_.A-Z]|\z)")]
    private static partial Regex MockPrefix();
    [GeneratedRegex(@"(\.(test|spec|e2e|eval|stories)\.[^.]+\z|\.(test|spec)-d\.[cm]?[jt]sx?\z|\.cy\.[cm]?[jt]sx?\z|_(tests?|spec)\.[^.]+\z|^test_.+\.py\z|^conftest\.py\z|^(vitest|jest)\.setup\.[^.]+\z)", IgnoreCase)]
    private static partial Regex TestName();
    [GeneratedRegex(@"(Tests?|Spec)\.(java|kt|kts|scala|groovy|cs|php|swift|m)\z")]
    private static partial Regex ClassTestName();
    [GeneratedRegex(@"\.(md|mdx|markdown|rst|adoc|txt)\z", IgnoreCase)]
    private static partial Regex DocsName();
    [GeneratedRegex(@"^(requirements.*|constraints.*|CMakeLists|robots|llms)\.txt\z", IgnoreCase)]
    private static partial Regex NotDocsName();
}
