using System.Collections;
using System.Reflection;
using LiberCode.Core.Orchestration;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePaletteRankGroupsVectors()
    {
        const BindingFlags methods = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var assembly = typeof(MainWindow).Assembly;
        // The actual internal production types are intentionally not made
        // public for this test. No alternate scorer or ranker is supplied.
        var palette = assembly.GetType("LiberCode.Views.WorkspaceCommandPalette", throwOnError: true)!;
        var item = assembly.GetType("LiberCode.Views.WorkspacePaletteItem", throwOnError: true)!;
        var ctor = item.GetConstructor(members, null,
            [typeof(string), typeof(string), typeof(string), typeof(string), typeof(Action), typeof(Func<bool>),
             typeof(string), typeof(int), typeof(DateTimeOffset?), typeof(bool), typeof(bool)], null)
            ?? throw new InvalidOperationException("Actual palette item constructor is missing.");
        var rank = palette.GetMethod("RankItems", methods, null,
            [typeof(IEnumerable<>).MakeGenericType(item), typeof(ThreadSearchQuery)], null)
            ?? throw new InvalidOperationException("Actual production palette rank function is missing.");
        var label = item.GetProperty("Label", members)!;
        var kind = item.GetProperty("Kind", members)!;
        var query = new ThreadSearchQuery("settings");
        var ran = false;
        Action neverRun = () => ran = true;

        // Frozen paletteSearch.test.ts:548, exact groups and labels in given order.
        (int Group, string Label)[] source =
        [
            (0, "Open settings"),
            (0, "New thread"),
            (1, "Settings sync rewrite"),
            (1, "Thread settings"),
            (2, "Settings app"),
        ];
        Require(query.ScorePaletteTerm("Open settings") == query.ScorePaletteTerm("Settings sync rewrite") &&
            query.ScorePaletteTerm("Open settings") == query.ScorePaletteTerm("Thread settings") &&
            query.ScorePaletteTerm("Open settings") == query.ScorePaletteTerm("Settings app") &&
            query.ScorePaletteTerm("Open settings") > 0 && query.ScorePaletteTerm("New thread") < 0,
            "the actual production title matcher establishes the four equal hits and one nonmatch");
        Console.WriteLine("Palette group vectors preflight: actual production palette types, exact five frozen items, four tied title hits and one nonmatch.");
        (int Group, string Label)[] expected =
        [
            (0, "Open settings"),
            (1, "Settings sync rewrite"),
            (1, "Thread settings"),
            (2, "Settings app"),
        ];
        Require(Rank(source).SequenceEqual(expected) && !ran,
            "actual production grouped palette returns the complete exact frozen group order and membership");

        // The same production contract must preserve a different input group
        // order on equal best scores, and a better later group must win.
        (int Group, string Label)[] reordered = [(2, "Settings app"), (1, "Thread settings"),
            (1, "Settings sync rewrite"), (0, "Open settings"), (0, "New thread")];
        Require(Rank(reordered).SequenceEqual(reordered[..^1]) && !ran,
            "same four ties preserve the supplied group order and the supplied row order inside a group");
        (int Group, string Label)[] unequal = [(1, "Settingsync rewrite"), (2, "Settings app"), (0, "New thread")];
        Require(query.ScorePaletteTerm(unequal[1].Label) > query.ScorePaletteTerm(unequal[0].Label) &&
            Rank(unequal).SequenceEqual([unequal[1], unequal[0]]) && !ran,
            "the actual palette orders a higher best-score group first and excludes the nonmatch");
        Console.WriteLine("Palette group vectors accepted: exact frozen ordered groups and memberships, reversed ties and better later group, no action executed.");

        (int Group, string Label)[] Rank((int Group, string Label)[] input)
        {
            var native = Array.CreateInstance(item, input.Length);
            for (var index = 0; index < input.Length; index++)
                native.SetValue(ctor.Invoke([input[index].Label, "", "", null, neverRun, null, null,
                    input[index].Group, null, false, false]), index);
            var output = rank.Invoke(null, [native, query]) as IEnumerable
                ?? throw new InvalidOperationException("Actual production ranker did not return its result sequence.");
            var result = new List<(int Group, string Label)>();
            foreach (var value in output)
            {
                Require(value is not null && item.IsInstanceOfType(value) &&
                    native.Cast<object>().Any(candidate => ReferenceEquals(candidate, value)),
                    "the ranker only returns unchanged members of the supplied actual catalog");
                result.Add(((int)kind.GetValue(value)!, (string)label.GetValue(value)!));
            }
            return result.ToArray();
        }
    }
}
