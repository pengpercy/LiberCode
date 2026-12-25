using LiberCode.Core.Terminal;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void TerminalCompilerLocation(bool checkAddress = false, bool checkMixedLinks = false, bool checkGrepFallback = false,
        bool checkQuotedEnoent = false, bool checkWrappedSource = false)
    {
        // The quoted hard-row fixture must fit a bounded native viewport even
        // when the test runner supplies a private, nested temporary profile.
        var temp = Directory.CreateTempSubdirectory(checkQuotedEnoent ? "lq-" : "libercode-terminal-compiler-location-");
        try
        {
            var root = temp.CreateSubdirectory("checkout").FullName;
            var source = Path.Combine(root, "main.go");
            File.WriteAllLines(source, Enumerable.Range(1, 12).Select(i => $"// source line {i}"));
            var outside = Path.Combine(temp.FullName, "outside.go");
            File.WriteAllText(outside, "// outside scope");
            using var engine = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "workspace.sqlite"));
            engine.WriteSetting("project.location:terminal-fixture", root);
            if (checkQuotedEnoent)
            {
                // Use a supported persistent typography preference so the
                // real headless terminal has enough physical columns.
                engine.WriteSetting("appearance.type-enabled", "1");
                engine.WriteSetting("appearance.type-terminal", "9");
            }
            var conversation = engine.CreateThread("terminal-fixture", "Terminal fixture", "Compiler output", Selection);
            var workspace = new MainWindowViewModel(engine) { ActiveThread = conversation };
            using var tab = new TerminalTab("fixture-terminal", "Inert compiler output", "");
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var route = typeof(MainWindowViewModel).GetMethod("CurrentInteractiveTerminalRoute", hidden)!.Invoke(workspace, []);
            typeof(TerminalTab).GetProperty("InteractiveRoute", hidden)!.SetValue(tab, route);
            workspace.Terminals.Add(tab);
            workspace.ActiveTerminal = tab;
            workspace.IsTerminalOpen = true;

            var drawer = new TerminalDrawer { DataContext = workspace };
            var window = new Window { Width = checkQuotedEnoent ? 1620 : 745, Height = 350, Content = drawer };
            if (checkQuotedEnoent)
            {
                Require(workspace.Settings.TypographyEnabled && workspace.Settings.Typography.TerminalFontSize == 9d,
                    "the quoted fixture uses the real persisted supported terminal typography preference");
                // This isolated drawer host mirrors MainWindow's ordinary
                // dynamic typography resource; it never changes the VT grid directly.
                window.Resources["WorkspaceTerminalFontSize"] = workspace.Settings.Typography.TerminalFontSize;
            }
            var browser = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, browser.Add);
            window.Show();
            try
            {
                const string diagnostic = "./main.go:10:5: undefined: x";
                tab.ScreenBuffer.FeedText(diagnostic + "\r\n./missing.go:3:1: missing\r\n../outside.go:1:1: outside");
                Pump(100);
                var canvas = drawer.FindControl<TerminalCanvas>("PrimaryTerminalCanvas")!;
                Require(ReferenceEquals(canvas.Session, tab), "actual terminal canvas shows synthetic compiler output without a shell");
                if (checkQuotedEnoent)
                    Require(canvas.TerminalFontSize == 9d,
                        "the real mounted terminal resolves the supported nine-point typography resource");
                var mod = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                if (checkMixedLinks)
                {
                    TerminalMixedLinks(root, outside, workspace, tab, canvas, mod, ClickCell, browser);
                    Require(engine.GetThread(conversation.ThreadId)!.Turns.Count == 0 && tab.WorkingDirectory is null,
                        "no terminal process, input or message send was needed");
                    return;
                }
                ClickCell(row: 0, col: 3, RawInputModifiers.None);
                ClickCell(row: 0, col: "./main.go:10:5".Length, mod);
                ClickCell(row: 0, col: diagnostic.IndexOf("undefined", StringComparison.Ordinal), mod);
                ClickCell(row: 1, col: 3, mod);
                ClickCell(row: 2, col: 4, mod);
                Pump(140);
                Require(workspace.ActiveInspectorFile is null && workspace.OpenFiles.Count == 0,
                    "plain selection, delimiter/prose, nonexistent and out-of-checkout references do not open the inspector");

                // Force an absolute, foreign path to wrap just before its
                // otherwise valid-looking local basename. It is not a new
                // logical line, despite the relative-looking continuation.
                var columns = tab.ScreenBuffer.GetSnapshot(0).Columns;
                tab.ScreenBuffer.FeedText("\r\n/" + new string('x', columns - 2) + "/main.go:10:5: undefined: x");
                Pump(70);
                var continuation = tab.ScreenBuffer.GetSnapshot(0).Lines[4];
                Require(new string(continuation.Take(12).Select(cell => cell.Char).ToArray()) == "main.go:10:5",
                    "VT autowrap placed the unowned diagnostic suffix at the next physical row");
                ClickCell(row: 4, col: 3, mod);
                Pump(150);
                Require(workspace.ActiveInspectorFile is null,
                    "a physical-row suffix of a wrapped out-of-scope path cannot open an unrelated local source file");

                ClickCell(row: 0, col: 3, mod);
                for (var i = 0; i < 100 && workspace.ActiveInspectorFile is null; i++) Pump(25);
                Require(workspace.ActiveInspectorFile is { LineRange: "10", Column: 5 } opened &&
                    opened.FullPath == source && workspace.OpenFiles.Count == 1,
                    "the frozen compiler location opens exactly main.go at 10:5 without including its trailing diagnostic colon");

                if (checkWrappedSource)
                {
                    // The first segment ends in the basename; the second can
                    // look like an unrelated diagnostic, but has no namesake.
                    const string relative = "./src/wrapped-owned-source.cs";
                    const string location = relative + ":2:1";
                    const string full = location + ": error fixture";
                    const int split = 15;
                    const string raw = "// first\n// real second line\n// last\n";
                    const string clearScreen = "\u001b[2J\u001b[H";
                    var target = Path.Combine(root, relative[2..]);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllText(target, raw);
                    var suffix = full[split..];
                    var unrelated = relative[split..];
                    var ready = typeof(MainWindowViewModel).GetProperty("InspectorSourceViewportReady", hidden)!;
                    var preview = typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!;
                    var navigation = typeof(MainWindowViewModel).GetField("_terminalCompilerNavigation", hidden)!;
                    int Requests() => (int)navigation.GetValue(workspace)!;
                    bool ExactPreview() => workspace.ActiveInspectorFile is { LineRange: "2", Column: 1 } opened &&
                        opened.FullPath == target && ready.GetValue(workspace) is true &&
                        Equals(preview.GetValue(workspace), raw) &&
                        workspace.InspectorFileLines.Any(line => line.IsTarget && line.Number == 2 && line.Text == "// real second line");
                    bool InertSource() => workspace.ActiveInspectorFile is { LineRange: "10", Column: 5 } opened &&
                        opened.FullPath == source;
                    string Row(TerminalRenderSnapshot frame, int row, int count) =>
                        new(frame.Lines[row].Take(count).Select(cell => cell.Char).ToArray());

                    // Render and navigate the matching unwrapped file first to
                    // prove route, permission, hit-testing and preview readiness.
                    tab.ScreenBuffer.FeedText(clearScreen + full + "\r\n" + diagnostic);
                    Pump(100);
                    var unwrapped = tab.ScreenBuffer.GetSourceLocationSnapshot(0);
                    Require(unwrapped.Columns > full.Length && unwrapped.Lines.Length >= 3 &&
                        Row(unwrapped, 0, full.Length) == full && Row(unwrapped, 1, diagnostic.Length) == diagnostic &&
                        !TerminalLogicalLink.IsSoftWrapped(unwrapped, 0) && File.Exists(target) &&
                        !File.Exists(Path.Combine(root, unrelated)) && !File.Exists(Path.Combine(root, "src", unrelated)) &&
                        ReferenceEquals(window.InputHitTest(ViewCell(0, 5).Point), canvas) &&
                        ReferenceEquals(window.InputHitTest(ViewCell(1, 4).Point), canvas),
                        "mounted compiler preflight is a real ordinary checkout file with no unrelated suffix namesake");
                    ClickCell(0, 5, mod);
                    WaitFor(ExactPreview, "the unwrapped control opens the actual checkout file and its exact raw line 2:1");
                    ClickCell(1, 4, mod);
                    WaitFor(InertSource, "the existing ordinary source is restored after unwrapped preflight");

                    const int physicalFirst = 2; // Below the floating terminal toolbar.
                    const int physicalSecond = physicalFirst + 1;
                    const int physicalControl = physicalSecond + 1;
                    const string belowToolbar = "\r\n\r\n";
                    var padding = new string(' ', unwrapped.Columns - split);
                    // Same glyph slices as the true autowrap, but separated by
                    // hard CRLF. Do not feed strings through a parser helper.
                    tab.ScreenBuffer.FeedText(clearScreen + belowToolbar + padding + full[..split] + "\r\n" + suffix + "\r\n" + diagnostic);
                    Pump(105);
                    var hard = tab.ScreenBuffer.GetSourceLocationSnapshot(0);
                    Require(Row(hard, physicalFirst, hard.Columns) == padding + full[..split] &&
                        Row(hard, physicalSecond, suffix.Length) == suffix &&
                        !TerminalLogicalLink.IsSoftWrapped(hard, physicalFirst) && !TerminalLogicalLink.IsSoftWrapped(hard, physicalSecond),
                        "the negative fixture has identical visible slices separated by a real hard break");
                    var firstHit = padding.Length + 5;
                    const int secondHit = 4;
                    ClickCell(physicalFirst, firstHit, mod);
                    ClickCell(physicalSecond, secondHit, mod);
                    Pump(185);
                    Require(InertSource(), "hard line breaks cannot reconstruct the checkout source");

                    tab.ScreenBuffer.FeedText(clearScreen + belowToolbar + padding + full + "\r\n" + diagnostic);
                    Pump(105);
                    var wrapped = tab.ScreenBuffer.GetSourceLocationSnapshot(0);
                    Require(Row(wrapped, physicalFirst, wrapped.Columns) == padding + full[..split] &&
                        Row(wrapped, physicalSecond, suffix.Length) == suffix && Row(wrapped, physicalControl, diagnostic.Length) == diagnostic &&
                        wrapped.RowWraps[physicalFirst].WrapsToNextAfterColumn == wrapped.Columns && wrapped.RowWraps[physicalSecond].IsContinuation &&
                        !wrapped.RowWraps[physicalSecond].WrapsToNextAfterColumn.HasValue &&
                        ReferenceEquals(window.InputHitTest(ViewCell(physicalFirst, firstHit).Point), canvas) &&
                        ReferenceEquals(window.InputHitTest(ViewCell(physicalSecond, secondHit).Point), canvas) &&
                        InertSource() && canvas.IsFocused,
                        $"both exact hit cells are mounted on one real soft-wrapped diagnostic before any activation: " +
                        $"rows={Row(wrapped, physicalFirst, wrapped.Columns) == padding + full[..split]}/" +
                        $"{Row(wrapped, physicalSecond, suffix.Length) == suffix}/" +
                        $"{Row(wrapped, physicalControl, diagnostic.Length) == diagnostic}, " +
                        $"edges={wrapped.RowWraps[physicalFirst]}/{wrapped.RowWraps[physicalSecond]}, " +
                        $"hit={window.InputHitTest(ViewCell(physicalFirst, firstHit).Point)?.GetType().Name}/" +
                        $"{window.InputHitTest(ViewCell(physicalSecond, secondHit).Point)?.GetType().Name}, " +
                        $"owner={InertSource()}/{canvas.IsFocused}");
                    var baselineRequests = Requests();
                    ClickCell(physicalFirst, firstHit, RawInputModifiers.None);
                    ClickCell(physicalSecond, location.Length - split, mod);
                    ClickCell(physicalSecond, suffix.IndexOf("error", StringComparison.Ordinal), mod);
                    Pump(120);
                    Require(Requests() == baselineRequests && InertSource(),
                        "unmodified selection, trailing delimiter and diagnostic prose do not activate the wrapped path");
                    Console.WriteLine("W1169 wrapped compiler preflight: actual VT soft wrap, identical inert hard break, unwrapped positive and both physical hit cells proven.");

                    ClickCell(physicalFirst, firstHit, mod);
                    for (var i = 0; i < 85 && !ExactPreview(); i++) Pump(25);
                    Require(ExactPreview(),
                        "W1169 wrapped compiler semantic gap: modifier-click on the first physical segment must open the full checkout source at 2:1.");
                    ClickCell(physicalControl, 4, mod);
                    WaitFor(InertSource, "restore the control source so the continuation must activate independently");
                    ClickCell(physicalSecond, secondHit, mod);
                    WaitFor(ExactPreview, "modifier-click on the continuation opens the full path, exact coordinates and raw preview independently");
                    Require(workspace.OpenFiles.Count == 2 && canvas.IsFocused && browser.Count == 0 &&
                        engine.GetThread(conversation.ThreadId)!.Turns.Count == 0 && tab.WorkingDirectory is null &&
                        File.ReadAllText(target) == raw,
                        "two hits use the same preview without shell, external launch, file modification or send");
                    Console.WriteLine("W1169 wrapped compiler accepted: both physical halves independently resolve the same verified checkout file and line without broadening file authority.");
                    return;
                }

                if (checkQuotedEnoent)
                {
                    // Frozen terminal-links.test.ts:182, Unix ENOENT member only.
                    var spaced = Path.Combine(root, "my file.txt");
                    const string witness = "exact spaced path fixture";
                    File.WriteAllText(spaced, witness);
                    var row = "{\"msg\":\"ENOENT: no such file, open '" + spaced + "'\"}";
                    var foreign = "{\"msg\":\"ENOENT: no such file, open '" + outside + "'\"}";
                    var start = row.IndexOf(spaced, StringComparison.Ordinal);
                    var foreignStart = foreign.IndexOf(outside, StringComparison.Ordinal);
                    tab.ScreenBuffer.FeedText("\u001b[2J\u001b[H" + row + "\r\n" + foreign);
                    Pump(100);
                    var rendered = tab.ScreenBuffer.GetSnapshot(0);
                    Console.WriteLine($"W1112 quoted preflight geometry: columns={rendered.Columns}, row={row.Length}, foreign={foreign.Length}, " +
                        $"linuxCompatible={!OperatingSystem.IsWindows()}, focus={canvas.IsFocused}, session={ReferenceEquals(canvas.Session, tab)}, " +
                        $"row0={rendered.Lines.Length > 0 && new string(rendered.Lines[0].Take(row.Length).Select(cell => cell.Char).ToArray()) == row}, " +
                        $"row1={rendered.Lines.Length > 1 && new string(rendered.Lines[1].Take(foreign.Length).Select(cell => cell.Char).ToArray()) == foreign}, " +
                        $"witness={File.ReadAllText(spaced) == witness}, source={workspace.ActiveInspectorFile?.FullPath == source}");
                    Require(!OperatingSystem.IsWindows() && canvas.IsFocused && ReferenceEquals(canvas.Session, tab) &&
                        rendered.Columns > Math.Max(row.Length, foreign.Length) &&
                        new string(rendered.Lines[0].Take(row.Length).Select(cell => cell.Char).ToArray()) == row &&
                        new string(rendered.Lines[1].Take(foreign.Length).Select(cell => cell.Char).ToArray()) == foreign &&
                        File.ReadAllText(spaced) == witness && workspace.ActiveInspectorFile?.FullPath == source,
                        "the real terminal mounted exact quoted ENOENT cells after proven ordinary compiler navigation");
                    Console.WriteLine("W1112 native preflight: actual terminal renders a quoted spaced Unix ENOENT path in the owned checkout.");
                    var navigation = typeof(MainWindowViewModel).GetField("_terminalCompilerNavigation", hidden)!;
                    int Requests() => (int)navigation.GetValue(workspace)!;
                    var beforeRequests = Requests();
                    ClickCell(0, start + 2, RawInputModifiers.None);
                    ClickCell(0, row.IndexOf("ENOENT", StringComparison.Ordinal), mod);
                    ClickCell(0, start - 1, mod);
                    ClickCell(0, start + spaced.Length, mod);
                    Require(Requests() == beforeRequests && workspace.ActiveInspectorFile?.FullPath == source,
                        "plain selection, surrounding quotes and prose never dispatch local file navigation");
                    ClickCell(1, foreignStart + 2, mod);
                    Pump(200);
                    Require(workspace.ActiveInspectorFile?.FullPath == source && workspace.OpenFiles.Count == 1 && browser.Count == 0,
                        "a quoted file outside the owner checkout never opens or launches externally");
                    var pathColumn = start + spaced.LastIndexOf(' ');
                    var clickSnapshot = tab.ScreenBuffer.GetSourceLocationSnapshot(0);
                    var pointerHit = window.InputHitTest(ViewCell(0, pathColumn).Point);
                    Console.WriteLine($"W1112 click scope: history={clickSnapshot.ScrollbackCount}, known={clickSnapshot.KnownHardDiagnosticRows[0]}, wrapped={TerminalLogicalLink.IsSoftWrapped(clickSnapshot, 0)}, lexical={TerminalCompilerLink.At(row, pathColumn) is not null}, cell={TerminalCompilerLink.AtCell(clickSnapshot, (0, pathColumn)) is not null}, hit={pointerHit?.GetType().Name}");
                    ClickCell(0, pathColumn, mod);
                    WaitFor(() => workspace.ActiveInspectorFile?.FullPath == spaced,
                        "W1112 red: primary click inside the quoted ENOENT span must open the exact spaced local file.");
                    var ready = typeof(MainWindowViewModel).GetProperty("InspectorSourceViewportReady", hidden)!;
                    var rawPreview = typeof(MainWindowViewModel).GetProperty("InspectorSelectableSource", hidden)!;
                    WaitFor(() => ready.GetValue(workspace) is true && Equals(rawPreview.GetValue(workspace), witness),
                        "the exact newly opened file renders its original raw text without invented coordinates");
                    Require(workspace.ActiveInspectorFile is { LineRange: null, Column: null } &&
                        workspace.OpenFiles.Count == 2 && tab.WorkingDirectory is null && canvas.IsFocused &&
                        browser.Count == 0 && engine.GetThread(conversation.ThreadId)!.Turns.Count == 0 &&
                        File.ReadAllText(spaced) == witness,
                        "only the authorized exact local file opens, without invented coordinates, browser, shell or message");
                    var history = new VtScreenBuffer(rendered.Columns, 5);
                    history.FeedText(string.Concat(Enumerable.Repeat("retained hard history\r\n", 9)) + "\u001b[2J\u001b[H" + row);
                    var withHistory = history.GetSourceLocationSnapshot(0);
                    Require(withHistory.ScrollbackCount > 0 && withHistory.KnownHardDiagnosticRows[0] &&
                        TerminalCompilerLink.AtCell(withHistory, (0, pathColumn))?.Path == spaced,
                        "a complete hard first row is eligible with real retained scrollback");
                    var unknown = withHistory with { KnownHardDiagnosticRows = [] };
                    Require(TerminalCompilerLink.AtCell(unknown, (0, start + 2)) is null,
                        "unknown cropped first-row boundaries remain ineligible");
                    var wrapped = new VtScreenBuffer(rendered.Columns, 5);
                    wrapped.FeedText(new string('x', rendered.Columns) + row);
                    Require(TerminalLogicalLink.IsSoftWrapped(wrapped.GetSourceLocationSnapshot(0), 1) &&
                        TerminalCompilerLink.AtCell(wrapped.GetSourceLocationSnapshot(0), (1, start + 2)) is null,
                        "a real wrapped continuation cannot act as an independent diagnostic");
                    wrapped.Resize(rendered.Columns, 6);
                    var resized = wrapped.GetSourceLocationSnapshot(0);
                    Require(!resized.KnownHardDiagnosticRows[1] &&
                        TerminalCompilerLink.AtCell(resized, (1, start + 2)) is null,
                        "height-only resize with unknown copied-row provenance never admits the continuation");
                    var cases = System.Text.Json.JsonSerializer.Deserialize<QuotedTerminalMatrixCase[]>(FrozenQuotedTerminalMatrix)!;
                    var scanner = typeof(LiberCode.Core.Terminal.TerminalCompilerLink).Assembly
                        .GetType("LiberCode.Core.Terminal.TerminalQuotedPathDiscovery")!
                        .GetMethod("Scan", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
                    Require(cases.Length == 10, "all frozen lexical vectors are present");
                    foreach (var lexicalCase in cases)
                    {
                        var actual = ((Array)scanner.Invoke(null, [lexicalCase.Row])!).Cast<object>().Select(item =>
                        {
                            var type = item.GetType();
                            return ((string)type.GetProperty("Text")!.GetValue(item)!,
                                (int)type.GetProperty("Start")!.GetValue(item)!,
                                (int)type.GetProperty("End")!.GetValue(item)!);
                        }).ToArray();
                        var expected = lexicalCase.Paths.Select(path =>
                        {
                            var start = lexicalCase.Row.IndexOf(path, StringComparison.Ordinal);
                            return (path, start, start + path.Length);
                        });
                        Require(actual.SequenceEqual(expected), "the frozen quote matrix preserves exact original paths and offsets");
                    }
                    Console.WriteLine("W1112 frozen terminal quote matrix: exact ten raw-column vectors.");
                    Console.WriteLine("W1112 native terminal ENOENT: exact quoted spaced local file opens; quotes, prose and foreign path remain inert.");
                    return;
                }

                if (checkGrepFallback)
                {
                    // Frozen terminal-links.test.ts:124. A mounted local terminal,
                    // a disposable checkout, and no shell or external application.
                    const string prefix = "./src/a.js:1";
                    const string token = prefix + ":function";
                    const string row = token + " inner() {";
                    var folder = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
                    var fallback = Path.Combine(folder, "a.js");
                    var literal = Path.Combine(folder, "a.js:1:function");
                    File.WriteAllText(fallback, "// fallback marker\n");
                    tab.ScreenBuffer.FeedText("\u001b[2J\u001b[H" + row + "\r\n./../outside.go:1:function");
                    Pump(100);
                    var rendered = tab.ScreenBuffer.GetSnapshot(0);
                    Require(!OperatingSystem.IsWindows() && rendered.Columns > row.Length &&
                        new string(rendered.Lines[0].Take(row.Length).Select(cell => cell.Char).ToArray()) == row &&
                        ReferenceEquals(canvas.Session, tab) && canvas.IsFocused && File.Exists(fallback) && !File.Exists(literal),
                        "W1072 native preflight: ordinary compiler navigation and the exact grep row are mounted.");
                    Console.WriteLine("W1072 native preflight: ordinary compiler navigation and the exact grep row are mounted.");

                    ClickCell(0, prefix.Length + 1, mod);
                    ClickCell(0, 4, RawInputModifiers.None);
                    ClickCell(1, 4, mod);
                    Pump(200);
                    Require(workspace.ActiveInspectorFile?.FullPath == source && workspace.OpenFiles.Count == 1,
                        "grep suffix, plain selection and traversal cannot fall back to the shorter local location");

                    ClickCell(0, prefix.Length - 1, mod);
                    for (var i = 0; i < 100 && workspace.ActiveInspectorFile?.FullPath != fallback; i++) Pump(25);
                    Require(workspace.ActiveInspectorFile is { LineRange: "1", Column: null } shortFile &&
                        shortFile.FullPath == fallback, "W1072 red: the exact grep prefix must navigate to a.js at line 1.");
                    WaitFor(() => workspace.InspectorFileLines.Any(line => line.IsTarget && line.Number == 1 &&
                        line.Text == "// fallback marker"), "the fallback highlights the actual source line");

                    // Keep the original old-version failure above. These moves exercise
                    // the actual hover cache boundary separately from click navigation.
                    var lastPrefix = prefix.Length - 1;
                    var firstSuffix = prefix.Length + 1;
                    bool IsCursor(StandardCursorType type) => canvas.Cursor?.ToString() == type.ToString();
                    bool HasHand() => canvas.IsPointerOver && IsCursor(StandardCursorType.Hand);
                    void Hover(int col) => window.MouseMove(ViewCell(0, col).Point, mod);
                    var hoverKey = OperatingSystem.IsMacOS() ? Key.LWin : Key.LeftCtrl;
                    window.KeyPress(hoverKey, mod, PhysicalKey.None, null);
                    Hover(lastPrefix);
                    WaitFor(HasHand, "the existing short fallback gets a hand over the last prefix cell");
                    Hover(firstSuffix);
                    Require(IsCursor(StandardCursorType.Ibeam), "crossing into the suffix immediately clears the short hover");
                    Pump(380);
                    Require(canvas.IsPointerOver && IsCursor(StandardCursorType.Ibeam) &&
                        workspace.ActiveInspectorFile?.FullPath == fallback && workspace.OpenFiles.Count == 2,
                        "a missing full literal keeps its suffix inert without navigating");

                    File.WriteAllText(literal, "// full literal marker\n");
                    Hover(prefix.Length); // Same token, but outside the fallback range.
                    Pump(30);
                    Hover(lastPrefix); // Change segments to invalidate the earlier negative suffix result.
                    WaitFor(HasHand, "the prefix is safely hoverable with the full literal present");
                    Hover(firstSuffix);
                    WaitFor(HasHand, "the existing full literal makes the suffix independently hoverable");
                    Require(workspace.ActiveInspectorFile?.FullPath == fallback && workspace.OpenFiles.Count == 2,
                        "affirmative full-literal hover does not activate or list a new file");
                    window.KeyRelease(hoverKey, RawInputModifiers.None, PhysicalKey.None, null);
                    Pump(55);
                    Require(IsCursor(StandardCursorType.Ibeam), "releasing the modifier clears the full-literal hover");
                    Console.WriteLine("W1072 hover: prefix and suffix reflect independently verified local targets without navigation.");
                    ClickCell(0, 4, mod);
                    WaitFor(() => workspace.ActiveInspectorFile?.FullPath == literal,
                        "the existing full literal wins even when clicking within the fallback prefix");
                    Require(workspace.ActiveInspectorFile is { LineRange: null, Column: null } &&
                        workspace.OpenFiles.Count == 3 && canvas.IsFocused && browser.Count == 0 &&
                        engine.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                        "the literal has no invented location; no duplicate files, browser, or send");
                    File.Delete(literal);
                    ClickCell(0, prefix.Length - 1, mod);
                    WaitFor(() => workspace.ActiveInspectorFile?.FullPath == fallback,
                        "the existing fallback is revalidated after the longer literal disappears");
                    File.WriteAllText(literal, "// recreated literal marker\n");
                    ClickCell(0, prefix.Length + 1, mod);
                    WaitFor(() => workspace.ActiveInspectorFile?.FullPath == literal,
                        "the same suffix may activate the full literal, but never a shorter target");
                    return;
                }

                if (checkAddress)
                {
                    // Frozen terminal-links.test.ts:40. Deliberately put an ordinary local
                    // file with this name in the checkout: a miss cannot be due to missing data.
                    const string prose = "see README.md, Node.js v22 on 127.0.0.1:3000";
                    var local = Path.Combine(root, "127.0.0.1");
                    File.WriteAllText(local, new string('\n', 2999) + "local marker\n");
                    tab.ScreenBuffer.FeedText("\u001b[2J\u001b[H" + prose + "\r\n./127.0.0.1:3000");
                    Pump(100);
                    var visible = tab.ScreenBuffer.GetSnapshot(0);
                    Require(new string(visible.Lines[0].Take(prose.Length).Select(cell => cell.Char).ToArray()) == prose &&
                        canvas.IsFocused && File.Exists(local), "the complete prose and its local namesake are present");

                    var navigation = typeof(MainWindowViewModel).GetField("_terminalCompilerNavigation", hidden)!;
                    int Requests() => (int)navigation.GetValue(workspace)!;
                    var before = Requests();
                    ClickCell(0, prose.IndexOf("127.", StringComparison.Ordinal) + 1, mod);
                    if (Requests() != before)
                        WaitFor(() => workspace.ActiveInspectorFile?.FullPath == local, "an unexpected navigation reached the local namesake");
                    var openedAddress = workspace.ActiveInspectorFile is { LineRange: "3000" } wrong && wrong.FullPath == local;
                    Require(Requests() == before && workspace.ActiveInspectorFile?.FullPath == source && workspace.OpenFiles.Count == 1,
                        $"Prose address: openedNamesake={openedAddress}, tabs={workspace.OpenFiles.Count}");

                    ClickCell(1, 3, mod);
                    WaitFor(() => workspace.ActiveInspectorFile is { LineRange: "3000" } file && file.FullPath == local,
                        "an explicit relative path still opens the same local file at its specified line");
                    Require(workspace.OpenFiles.Count == 2 && canvas.IsFocused && engine.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                        "only explicit paths opened; the inert terminal retains focus without a send");
                    return;
                }

                if (!OperatingSystem.IsWindows())
                {
                    // Frozen terminal-links.test.ts:237. No compiler, shell or external editor.
                    const string span = "src/main.ts(42,7)";
                    const string typescript = span + ": error TS2322: Type mismatch";
                    const string dotnet = "src/Program.cs(12,7): warning CS0219: Unused variable";
                    var folder = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
                    var ts = Path.Combine(folder, "main.ts");
                    var cs = Path.Combine(folder, "Program.cs");
                    File.WriteAllLines(ts, Enumerable.Range(1, 48).Select(i => $"// TypeScript line {i}"));
                    File.WriteAllLines(cs, Enumerable.Range(1, 16).Select(i => $"// CSharp line {i}"));
                    File.CreateSymbolicLink(Path.Combine(folder, "foreign.ts"), outside);
                    tab.ScreenBuffer.FeedText("\u001b[2J\u001b[H" + typescript + "\r\n" + dotnet +
                        "\r\n../outside.go(1,1): warning CS0219: Not local\r\nsrc/foreign.ts(1,1): error TS2322: Linked" +
                        "\r\nsrc/main.ts(0,7): error TS2322: Invalid\r\nsrc/main.ts(42,7): ordinary output");
                    Pump(105);
                    var visible = tab.ScreenBuffer.GetSnapshot(0);
                    Require(visible.Columns > dotnet.Length &&
                        new string(visible.Lines[0].Take(typescript.Length).Select(cell => cell.Char).ToArray()) == typescript &&
                        new string(visible.Lines[1].Take(dotnet.Length).Select(cell => cell.Char).ToArray()) == dotnet,
                        "the exact TypeScript and dotnet locations are visible on real VT rows");
                    ClickCell(0, 5, RawInputModifiers.None);
                    ClickCell(0, span.Length, mod);
                    ClickCell(0, typescript.IndexOf("error", StringComparison.Ordinal), mod);
                    ClickCell(2, 4, mod);
                    ClickCell(3, 5, mod);
                    ClickCell(4, 5, mod);
                    ClickCell(5, 5, mod);
                    Pump(185);
                    Require(workspace.ActiveInspectorFile?.FullPath == source && workspace.OpenFiles.Count == 1,
                        "plain click, trailing colon, message, traversal, symlink, line zero and ordinary output leave the original tab alone");

                    ClickCell(0, span.Length - 1, mod);
                    for (var i = 0; i < 100 && workspace.ActiveInspectorFile?.FullPath != ts; i++) Pump(25);
                    Require(workspace.ActiveInspectorFile is { LineRange: "42", Column: 7 } script && script.FullPath == ts,
                        "modifier-click on the final parenthesis opens the checkout TypeScript file at 42:7");
                    WaitFor(() => workspace.InspectorFileLines.Any(row => row.IsTarget && row.Number == 42 &&
                        row.Text == "// TypeScript line 42"), "the source preview marks the actual TypeScript line");
                    ClickCell(1, 7, mod);
                    WaitFor(() => workspace.ActiveInspectorFile is { LineRange: "12", Column: 7 } program && program.FullPath == cs &&
                        workspace.InspectorFileLines.Any(row => row.IsTarget && row.Number == 12 && row.Text == "// CSharp line 12"),
                        "a dotnet warning uses the same location grammar and opens the exact CSharp line");
                    Require(canvas.IsFocused && engine.GetThread(conversation.ThreadId)!.Turns.Count == 0,
                        "compiler navigation neither sends a turn nor transfers terminal focus");

                    // Frozen terminal-links.test.ts:29. The only input is synthetic VT text.
                    const string location = "src/my contact@support.vue:12:3";
                    const string quoted = "see \"" + location + "\".";
                    var vue = Path.Combine(folder, "my contact@support.vue");
                    File.WriteAllLines(vue, Enumerable.Range(1, 16).Select(i => $"// Vue line {i}"));
                    File.CreateSymbolicLink(Path.Combine(folder, "foreign link.vue"), outside);
                    tab.ScreenBuffer.FeedText("\u001b[2J\u001b[H" + quoted +
                        "\r\nsee \"src/foreign link.vue:1:1\".\r\nsee \"../outside.go:1:1\".");
                    Pump(100);
                    var frame = tab.ScreenBuffer.GetSnapshot(0);
                    Require(frame.Columns > quoted.Length && ReferenceEquals(canvas.Session, tab) &&
                        new string(frame.Lines[0].Take(quoted.Length).Select(cell => cell.Char).ToArray()) == quoted,
                        "the quoted source with its spaces, column and punctuation is rendered in one VT row");
                    var previousCount = workspace.OpenFiles.Count;
                    ClickCell(0, 5, RawInputModifiers.None);
                    ClickCell(0, 4, mod);
                    ClickCell(0, 5 + location.Length, mod);
                    ClickCell(0, quoted.Length - 1, mod);
                    ClickCell(1, 11, mod);
                    ClickCell(2, 10, mod);
                    Pump(150);
                    Require(workspace.ActiveInspectorFile?.FullPath == cs && workspace.OpenFiles.Count == previousCount,
                        "selection, quotes, period, symlink and traversal leave the current source unchanged");
                    ClickCell(0, quoted.IndexOf(" contact", StringComparison.Ordinal), mod);
                    for (var i = 0; i < 100 && workspace.ActiveInspectorFile?.FullPath != vue; i++) Pump(20);
                    var stayedOnCSharp = workspace.ActiveInspectorFile?.FullPath == cs;
                    Require(workspace.ActiveInspectorFile is { LineRange: "12", Column: 3 } target && target.FullPath == vue,
                        $"Quoted diagnostic: space click did not open the entire path at 12:3, stayedOnCSharp={stayedOnCSharp}.");
                    WaitFor(() => workspace.InspectorFileLines.Any(row => row.IsTarget && row.Number == 12 && row.Text == "// Vue line 12"),
                        "the actual source preview marks the requested line of the filename with a space and at-sign");
                    Require(canvas.IsFocused && workspace.OpenFiles.Count == previousCount + 1 &&
                        engine.GetThread(conversation.ThreadId)!.Turns.Count == 0, "one local preview, no send or focus transfer");
                }

                if (OperatingSystem.IsWindows())
                {
                    var sourceFolder = Directory.CreateDirectory(Path.Combine(root, "src folder")).FullName;
                    var windowsSource = Path.Combine(sourceFolder, "my file.cs");
                    File.WriteAllLines(windowsSource, Enumerable.Range(1, 12).Select(i => $"// Windows source line {i}"));
                    var foreignFolder = Directory.CreateDirectory(Path.Combine(temp.FullName, "checkout other")).FullName;
                    var foreign = Path.Combine(foreignFolder, "my file.cs");
                    File.WriteAllText(foreign, "// not in the terminal checkout");
                    window.Width = 1500;
                    Pump(145);
                    var absolute = $"1>{windowsSource}(10,5)";
                    const string relative = @".\src folder\my file.cs:7:3";
                    tab.ScreenBuffer.FeedText($"\u001b[2J\u001b[H{absolute}: error CS0000\r\n{relative}: warning CS0001\r\n{foreign}(1,1): error");
                    Pump(145);
                    var windowsScreen = tab.ScreenBuffer.GetSnapshot(0);
                    Require(new string(windowsScreen.Lines[0].Take(absolute.Length).Select(cell => cell.Char).ToArray()) == absolute,
                        "the full Windows path with spaces is rendered on one native terminal row");
                    ClickCell(0, 5, RawInputModifiers.None);
                    ClickCell(0, absolute.Length, mod);
                    ClickCell(2, 5, mod);
                    Pump(165);
                    Require(workspace.ActiveInspectorFile?.FullPath == source && workspace.OpenFiles.Count == 1,
                        "plain click, diagnostic suffix and the existing adjacent checkout never open a file");
                    ClickCell(0, 5, mod);
                    for (var i = 0; i < 100 && workspace.ActiveInspectorFile?.FullPath != windowsSource; i++) Pump(25);
                    Require(canvas.IsFocused && workspace.ActiveInspectorFile is { LineRange: "10", Column: 5 } selected &&
                        selected.FullPath == windowsSource && workspace.OpenFiles.Count == 2,
                        "real Windows Ctrl+click opens the scoped absolute MSBuild destination and focuses the terminal");
                    ClickCell(1, 6, mod);
                    for (var i = 0; i < 100 && workspace.ActiveInspectorFile?.LineRange != "7"; i++) Pump(25);
                    Require(workspace.ActiveInspectorFile is { LineRange: "7", Column: 3 } same && same.FullPath == windowsSource &&
                        workspace.OpenFiles.Count == 2, "Windows backslash-relative location reuses that tab at the exact line and column");
                }

                (Point Point, double CellWidth, double CellHeight) ViewCell(int row, int col)
                {
                    var cellWidth = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                    var cellHeight = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                    var local = new Point(14 + (col + 0.5) * cellWidth, 10 + (row + 0.5) * cellHeight);
                    var point = canvas.TranslatePoint(local, window) ??
                        throw new InvalidOperationException("Missing terminal canvas.");
                    return (point, cellWidth, cellHeight);
                }

                void ClickCell(int row, int col, RawInputModifiers mods)
                {
                    var (point, cellWidth, cellHeight) = ViewCell(row, col);
                    if (checkMixedLinks)
                    {
                        // The floating terminal toolbar may cover the end of the
                        // first row. Probe that location without clicking it.
                        var hit = window.InputHitTest(point);
                        var top = window.InputHitTest(new Point(point.X, point.Y - row * cellHeight));
                        Console.WriteLine($"mixed VT ({row},{col}): hit={hit?.GetType().Name}, top={top?.GetType().Name}, width={cellWidth:F2}");
                        Require(ReferenceEquals(hit, canvas) && ReferenceEquals(canvas.Session, tab),
                            $"mixed link pointer must reach its original terminal canvas at ({row},{col}), got {hit?.GetType().Name}");
                    }
                    window.MouseDown(point, MouseButton.Left, mods);
                    window.MouseUp(point, MouseButton.Left, mods);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            }
        }
        finally { temp.Delete(recursive: true); }
    }
    private sealed record QuotedTerminalMatrixCase(string Row, string[] Paths);
    private const string FrozenQuotedTerminalMatrix = """[{"Row": "grep -n \"TODO\" src/app.ts | grep -v \"done\"", "Paths": ["src/app.ts"], "Windows": false}, {"Row": "don't edit src/app.ts — it's generated", "Paths": ["src/app.ts"], "Windows": false}, {"Row": "{\"msg\":\"Failed to load \\\"src/my app.ts:12:4\\\" from disk\"}", "Paths": ["src/my app.ts:12:4"], "Windows": false}, {"Row": "copy \"..\\my dir\\\" \"\\\\server\\my share\\\" \"My Folder\\child\\\"", "Paths": ["..\\my dir\\", "\\\\server\\my share\\", "My Folder\\child\\"], "Windows": true}, {"Row": "{\"msg\":\"ENOENT: no such file, open '/tmp/my file.txt'\"}", "Paths": ["/tmp/my file.txt"], "Windows": false}, {"Row": "echo \"it's 'src/my file.ts'\"", "Paths": ["src/my file.ts"], "Windows": false}, {"Row": "print(b'my dir/a.txt')", "Paths": ["my dir/a.txt"], "Windows": false}, {"Row": "'Program Files/x.txt's", "Paths": ["Program Files/x.txt"], "Windows": false}, {"Row": "echo '\"' \"/my folder/app.ts\"", "Paths": ["/my folder/app.ts"], "Windows": false}, {"Row": "end of a wrapped string\" then \"src/my file.ts\"", "Paths": ["src/my file.ts"], "Windows": false}]""";
}
