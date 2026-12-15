using System.Reflection;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen terminal-links.test.ts:47. Real VT hit tests on a native checkout;
    // no browser, external launch, provider or shell.
    private static void TerminalMixedLinks(string root, string outside, MainWindowViewModel vm, TerminalTab tab,
        TerminalCanvas canvas, RawInputModifiers modifier, Action<int, int, RawInputModifiers> click,
        List<Uri> browser)
    {
        const string quoted = "Jane Doe/index.ts:12";
        const string url = "https://example.com/docs";
        const string relative = "src/index.ts";
        const string row = "\"" + quoted + "\" " + url + " " + relative;
        var first = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Jane Doe")).FullName, "index.ts");
        var second = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "src")).FullName, "index.ts");
        File.WriteAllLines(first, Enumerable.Range(1, 14).Select(i => $"// quoted {i}"));
        File.WriteAllText(second, "// unnumbered");
        var decoy = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Doe")).FullName, "index.ts");
        File.WriteAllText(decoy, "// wrong suffix");
        File.WriteAllText(Path.Combine(root, "index.ts"), "// wrong basename");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "example.com")).FullName, "docs"), "wrong URL");
        var linked = Path.Combine(root, "src", "linked.ts");
        if (!OperatingSystem.IsWindows()) File.CreateSymbolicLink(linked, outside);
        var bad = row.Replace(relative, "../outside.go", StringComparison.Ordinal);
        var symlink = row.Replace(relative, "src/linked.ts", StringComparison.Ordinal);
        tab.ScreenBuffer.FeedText("\u001b[2J\u001b[4;1H" + row + "\r\n" + bad + "\r\n" + symlink);
        Pump(110);
        var screen = tab.ScreenBuffer.GetSnapshot(0);
        Require(screen.Rows > 6 && screen.Columns > symlink.Length && ReferenceEquals(canvas.Session, tab) &&
            new string(screen.Lines[3].Take(row.Length).Select(cell => cell.Char).ToArray()) == row,
            "the complete list fits a single physical terminal row");

        var field = typeof(MainWindowViewModel).GetField("_terminalCompilerNavigation", BindingFlags.Instance | BindingFlags.NonPublic)!;
        int Requests() => (int)field.GetValue(vm)!;
        var before = Requests();
        click(3, 3, RawInputModifiers.None);
        click(3, 0, modifier);
        click(3, quoted.Length + 1, modifier);
        click(3, row.IndexOf("example", StringComparison.Ordinal), modifier);
        click(3, row.IndexOf("docs", StringComparison.Ordinal), modifier);
        click(3, row.Length - relative.Length - 1, modifier);
        Pump(100);
        Require(Requests() == before && vm.ActiveInspectorFile is null && vm.OpenFiles.Count == 0,
            "neither an ordinary click nor quotes, separators, URL host or path can request a local file");
        Require(browser.Select(uri => uri.AbsoluteUri).SequenceEqual([url, url]),
            "only explicit modifier clicks on the URL reach the injected link sink; no OS launcher is involved");

        click(3, row.IndexOf(' '), modifier);
        Require(Requests() == before + 1, "the mixed row must expose the complete quoted location through its interior space");
        WaitFor(() => vm.ActiveInspectorFile is { LineRange: "12", Column: null } file && file.FullPath == first &&
            vm.InspectorFileLines.Any(line => line.IsTarget && line.Number == 12 && line.Text == "// quoted 12"),
            "the quoted entry opens only its full checkout path at line 12");
        var final = LiberCode.Core.Terminal.TerminalCompilerLink.AtCell(tab.ScreenBuffer.GetSnapshot(0), (3, row.Length - 1));
        Require(final is { Path: relative, Column: null } && final.Start == row.Length - relative.Length &&
            final.End == row.Length && final?.Line is null,
            $"the last cell has exactly the unnumbered relative source span, got {final}");
        click(3, row.Length - 1, modifier);
        Require(Requests() == before + 2 && ReferenceEquals(canvas.Session, tab),
            $"the final cell dispatches exactly one request on its own canvas, requests={Requests() - before}");
        WaitFor(() => vm.ActiveInspectorFile?.FullPath == second,
            "the final cell navigates to the independent checkout-relative file");
        Require(vm.ActiveInspectorFile is { LineRange: null, Column: null },
            $"raw reference must not invent a location: line={vm.ActiveInspectorFile?.LineRange}, column={vm.ActiveInspectorFile?.Column}");
        WaitFor(() => vm.InspectorFileText.Contains("// unnumbered", StringComparison.Ordinal) &&
            vm.InspectorFileLines.Any(line => line.Number == 1 && !line.IsTarget && line.Text == "// unnumbered"),
            "the unnumbered source is visible with no target-line highlight");
        Require(Requests() == before + 2 && vm.OpenFiles.Count == 2 && canvas.IsFocused,
            "each explicit click resulted in exactly one local navigation and retained terminal focus");
        click(4, bad.Length - 5, modifier);
        click(5, symlink.Length - 2, modifier);
        Pump(190);
        Require(vm.OpenFiles.Count == 2 && vm.ActiveInspectorFile?.FullPath == second && canvas.IsFocused,
            "traversal and a linked file cannot leave the checkout or replace the current preview");

        // A double-width glyph wraps *before* the last cell. Keep the exact
        // same filenames; pad the separator to fit this real canvas width.
        var width = tab.ScreenBuffer.GetSnapshot(0).Columns;
        var padded = row.Insert(row.LastIndexOf(' '), new string(' ', width - row.Length - 1));
        tab.ScreenBuffer.FeedText("\u001b[2J\u001b[4;1H" + padded + "中\r\n" + padded + "\r\nnext");
        Pump(110);
        var wrapped = tab.ScreenBuffer.GetSnapshot(0);
        Require(wrapped.Rows > 6 && wrapped.Columns == width &&
            new string(wrapped.Lines[3].Select(cell => cell.Char).ToArray()) == padded + " " &&
            wrapped.Lines[4][0].Char == '中' &&
            (wrapped.Lines[4][1].Flags & LiberCode.Core.Terminal.TerminalCellFlags.WideContinuation) != 0 &&
            new string(wrapped.Lines[5].Select(cell => cell.Char).ToArray()) == padded + " " &&
            wrapped.Lines[6][0].Char == 'n', "two identical physical rows differ only in the following line");
        var prior = Requests();
        click(3, padded.IndexOf(' '), modifier);
        click(3, padded.Length - 6, modifier);
        Pump(135);
        Require(Requests() == prior && vm.ActiveInspectorFile?.FullPath == second && vm.OpenFiles.Count == 2,
            "a wide-glyph prewrap invalidates both file hits even though one terminal cell remains blank");
        click(5, padded.IndexOf(' '), modifier);
        WaitFor(() => Requests() == prior + 1 && vm.ActiveInspectorFile?.FullPath == first,
            "an explicit newline before ordinary text keeps the complete quoted file clickable");
        click(5, padded.Length - 6, modifier);
        WaitFor(() => Requests() == prior + 2 && vm.ActiveInspectorFile?.FullPath == second,
            "the matching relative file remains clickable on the complete row");
    }
}
