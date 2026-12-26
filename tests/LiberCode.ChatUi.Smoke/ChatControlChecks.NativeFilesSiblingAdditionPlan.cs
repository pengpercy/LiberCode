using LiberCode.Core.Projects;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeFilesSiblingAdditionPlan()
    {
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.FullName;
        LocalFileTreeEntry Entry(string parent, string name, bool directory = false)
        {
            var relative = parent.Length == 0 ? name : Path.Combine(parent, name);
            return new(name, Path.Combine(root, relative), relative, directory);
        }
        IReadOnlyList<LocalFileTreeEntry> Files(string parent, params string[] names) =>
            names.Select(name => Entry(parent, name)).ToArray();
        var before = new Dictionary<string, IReadOnlyList<LocalFileTreeEntry>>(StringComparer.Ordinal)
        {
            [""] = [Entry("", "a", true), Entry("", "b", true), Entry("", "z", true)],
            ["a"] = Files("a", "b.ts", "d.ts"),
            ["b"] = Files("b", "b.ts", "d.ts"),
            ["z"] = Files("z", "retained.ts")
        };
        var after = Copy();
        after["a"] = Files("a", "a.ts", "b.ts", "c.ts", "d.ts");
        after["b"] = Files("b", "a.ts", "b.ts", "c.ts", "d.ts");
        var runs = LocalFileTreeAdditionPlan.TryCreateSiblingFileBatch(before, after)
            ?? throw new InvalidOperationException("the exact two sibling addition witness is required");
        Require(runs.Select(run => (run.ParentRelativePath, run.ChildIndex, run.Entries.Single().Name))
            .SequenceEqual([("a", 0, "a.ts"), ("a", 1, "c.ts"), ("b", 0, "a.ts"), ("b", 1, "c.ts")]),
            "exact disjoint runs use original child indices, not shifted indices");
        // Mutating caller storage after capture cannot alter sealed entries.
        ((LocalFileTreeEntry[])after["a"])[0] = Entry("a", "replaced.ts");
        Require(runs[0].Entries.Single().Name == "a.ts", "the addition plan owns immutable entry arrays");
        var one = Copy(); one["a"] = Files("a", "a.ts", "b.ts", "c.ts", "d.ts");
        var oneRuns = LocalFileTreeAdditionPlan.TryCreateSiblingFileBatch(before, one)
            ?? throw new InvalidOperationException("one directory with disjoint original offsets must retain its rows");
        Require(oneRuns.Select(run => (run.ParentRelativePath, run.ChildIndex, run.Entries.Single().Name))
            .SequenceEqual([("a", 0, "a.ts"), ("a", 1, "c.ts")]) &&
            LocalFileTreeAdditionPlan.TryCreate(before, one) is null,
            "one nonroot directory with two literal insertion runs is admitted by the bounded batch only");
        var contiguous = Copy(); contiguous["a"] = Files("a", "a.ts", "aa.ts", "b.ts", "d.ts");
        Refuses(contiguous, "one contiguous run remains on the original single-addition path");
        Require(LocalFileTreeAdditionPlan.TryCreate(before, contiguous) is { ChildIndex: 0, Entries.Count: 2 },
            "the original contiguous insertion path remains available");
        var removed = Copy(); removed["a"] = Files("a", "a.ts", "c.ts", "d.ts");
        removed["b"] = Files("b", "a.ts", "b.ts", "d.ts");
        Refuses(removed, "old missing row cannot be mistaken for an insertion");
        var rootChanged = Copy(); rootChanged[""] = [.. before[""], Entry("", "new.ts")];
        rootChanged["b"] = Files("b", "a.ts", "b.ts", "d.ts");
        Refuses(rootChanged, "root addition is outside the sibling-file subset");
        var directory = Copy();
        directory["a"] = [Entry("a", "nested", true), .. before["a"]];
        directory["b"] = Files("b", "a.ts", "b.ts", "d.ts");
        Refuses(directory, "new directory is not a file-only insertion");
        var malformed = Copy(); malformed["a"] = [Entry("a", "a.ts") with { FullPath = Path.Combine(root, "outside.ts") }, .. before["a"]];
        malformed["b"] = Files("b", "a.ts", "b.ts", "d.ts");
        Refuses(malformed, "nonmatching entry path cannot acquire a plan");
        var over = Copy();
        over["a"] = [.. before["a"], .. Enumerable.Range(0, 512).Select(i => Entry("a", $"new{i:D3}.ts"))];
        over["b"] = Files("b", "b.ts", "d.ts", "e.ts");
        Refuses(over, "the bounded batch refuses a 513th file");
        Console.WriteLine("native Files sibling addition plan accepted: exact original indices, immutable runs and conservative complete-listing bounds");
        Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> Copy() => new(before, StringComparer.Ordinal);
        void Refuses(Dictionary<string, IReadOnlyList<LocalFileTreeEntry>> next, string reason) =>
            Require(LocalFileTreeAdditionPlan.TryCreateSiblingFileBatch(before, next) is null, reason);
    }
}
