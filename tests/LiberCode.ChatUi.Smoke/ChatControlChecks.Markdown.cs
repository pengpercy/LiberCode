using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void StreamedInsights()
    {
        const string source = "Settled\n\n> quote\n★ Insight ───\n\n  ★ Insight ───\nFirst\n\n" +
            "````txt\n  ───\n```\n````\n[link](https://example.invalid/)\n<script>untouched</script>\n  ───\n\nAfter";
        var streamed = new MarkdownBody();
        var full = new MarkdownBody();
        var window = new Window { Width = 720, Height = 500, Content = streamed };
        window.Show();
        try
        {
            for (var end = 0; end <= source.Length; end++)
            {
                var prefix = source[..end];
                streamed.SourceText = prefix;
                full.SourceText = prefix;
                Require(CalloutText(streamed).SequenceEqual(CalloutText(full)),
                    $"stream append and cold render agree at UTF-16 offset {end}");
                var projected = ThreadFind.VisibleMarkdownBlocks(prefix).Where(block => block.StartsWith("Insight", StringComparison.Ordinal));
                Require(CalloutText(streamed).SequenceEqual(projected), $"streamed callout and find text agree at offset {end}");
            }
            Pump(80);
            var card = streamed.GetVisualDescendants().OfType<Border>().Single(x => x.Classes.Contains("transcriptInsight"));
            var textBlock = card.GetVisualDescendants().OfType<FindTextBlock>().Single();
            Require(!card.GetVisualDescendants().OfType<Button>().Any() && textBlock.Text is { } text &&
                (textBlock.Inlines?.Count ?? 0) == 0 && text.Contains("[link](https://example.invalid/)", StringComparison.Ordinal) &&
                text.Contains("<script>untouched</script>", StringComparison.Ordinal) &&
                !text.Contains("After", StringComparison.Ordinal), "callout body is text-only and closes before following prose");
        }
        finally { window.Close(); }
        T3GithubAlertRendering();
        T3SharedMarkdownLists();
        T3NativeListSelectionCopy();
        T3NativeAssistantSelection();
        T3NativeMarkdownInertEditorLabelsAndLineBreaks();
        T3NativeFrontmatterMasking();
        T3NativeProseEscapes();
        T3NativeCommittedMarkdown();
        T3NativeMathProjection();
        T3NativeDisplayMath();
        Console.WriteLine("Streamed insight: every prefix equals cold render and find text; links and raw HTML are inert.");
    }

    private static void T3NativeMathProjection()
    {
        const string source = "Energy \\(E = mc^2\\) and $$\\sum_i x_i$$ done.";
        var body = new MarkdownBody();
        var window = new Window { Width = 810, Height = 360, Content = body };
        window.Show();
        try
        {
            for (var end = 1; end <= source.Length; end++)
            {
                body.SourceText = source[..end];
                var cold = new MarkdownBody { SourceText = body.SourceText };
                var blocks = (StackPanel)body.Content!;
                Require(Signature(blocks).SequenceEqual(Signature((StackPanel)cold.Content!)),
                    $"stream/cold agree at math offset {end}");
                Require(string.Concat(Signature(blocks).Select(x => x.Text)) == ThreadFind.VisibleMarkdown(body.SourceText),
                    $"stream/find agree at math offset {end}");
            }
            Require(FormulaRuns().SequenceEqual(new[] { "E = mc^2", @"\sum_i x_i" }), "stream settles as two formulas");
            body.SourceText = @"Inline $x^2$ and \(y_1\), display $$a+b$$ and \[c\].";
            Require(FormulaRuns().SequenceEqual(new[] { "x^2", "y_1", "a+b", "c" }) &&
                ThreadFind.VisibleMarkdown(body.SourceText) == "Inline x^2 and y_1, display a+b and c.",
                "four delimiters render selectable TeX and find agrees");
            body.SourceText = @"Cost $a\$b$ and \(\left(x\right)\). \[1\] Costs $5-$10; set $HOME,$PATH.";
            Require(FormulaRuns().SequenceEqual(new[] { @"a\$b", @"\left(x\right)" }) &&
                ThreadFind.VisibleMarkdown(body.SourceText).EndsWith("[1] Costs $5-$10; set $HOME,$PATH.", StringComparison.Ordinal),
                "preserve literal TeX escapes and leave citations, prices and shell variables as prose");
            body.SourceText = "| Name | Value |\n| --- | --- |\n" + @"| x | \(\frac{1}{|x|}\) |" + "\n\n- [ ] next";
            Pump(30);
            Require(body.GetVisualDescendants().OfType<FindTextBlock>().SelectMany(x => x.Inlines!.OfType<Run>())
                    .Count(x => x.FontStyle == FontStyle.Italic && x.Text == @"\frac{1}{|x|}") == 1 &&
                ThreadFind.VisibleMarkdownBlocks(body.SourceText).SequenceEqual(new[] { "Name", "Value", "x", @"\frac{1}{|x|}", "next" }),
                "TeX pipes stay in one native table cell");
        }
        finally { window.Close(); }

        IEnumerable<string?> FormulaRuns() => Signature((StackPanel)body.Content!)
            .Where(x => x.FontStyle == FontStyle.Italic).Select(x => x.Text);
        static IEnumerable<(string? Text, FontStyle FontStyle)> Signature(StackPanel blocks) =>
            blocks.Children.OfType<FindTextBlock>().SelectMany(x => x.Inlines!.OfType<Run>()).Select(x => (x.Text, x.FontStyle));
    }

    private static void T3NativeCommittedMarkdown()
    {
        const string ticks = "\u0060\u0060\u0060";
        const string start = "# Stable\r\n\r\nIntro\r\n";
        var streamed = new MarkdownBody { SourceText = start + ticks + "md" };
        var window = new Window { Width = 800, Height = 390, Content = streamed };
        window.Show();
        try
        {
            Pump(70);
            var panel = (StackPanel)streamed.Content!;
            var committed = panel.Children[0];
            Require(panel.Children.Count == 3, "open fence has its own native card");
            streamed.SourceText += "\u0060";
            var cold = new MarkdownBody { SourceText = streamed.SourceText };
            Require(ReferenceEquals(panel, streamed.Content) && ReferenceEquals(committed, panel.Children[0]) &&
                panel.Children.Count == 2 && ((StackPanel)cold.Content!).Children.Count == 2 &&
                Signature((FindTextBlock)panel.Children[1]) == Signature((FindTextBlock)((StackPanel)cold.Content!).Children[1]),
                "an invalidated end-of-stream fence merges into prior prose without repainting the settled heading");
            streamed.SourceText = "# Stable\r\n\r\n" + ticks + "\u0060md\r\n" + ticks + "\r\n\r\n# still code\r\n";
            var stableFenceParent = (StackPanel)streamed.Content!;
            var stableHeading = stableFenceParent.Children[0];
            streamed.SourceText += ticks + "\u0060 \t\r";
            streamed.SourceText += "\n\t \r\nafter";
            cold.SourceText = streamed.SourceText;
            Require(stableFenceParent.Children.Count == 3 && ReferenceEquals(stableHeading, stableFenceParent.Children[0]) &&
                stableFenceParent.Children.Select(x => x.GetType()).SequenceEqual(((StackPanel)cold.Content!).Children.Select(x => x.GetType())) &&
                Signature((FindTextBlock)stableFenceParent.Children[2]) == "after" &&
                ThreadFind.VisibleMarkdownBlocks(streamed.SourceText).SequenceEqual(new[] { "Stable", ticks + "\n\n# still code", "after" }),
                "four-character fence survives a short closer, split CRLF, and a whitespace closer");
        }
        finally { window.Close(); }
        Console.WriteLine("T3 Markdown chunks: mutable boundaries re-render without replacing settled native controls.");

        static string Signature(FindTextBlock text) => string.Concat(text.Inlines!.OfType<Run>().Select(x => x.Text));
    }

    private static void T3NativeProseEscapes()
    {
        const string prose = @"See C:\x and \*this\* and Note:\*that\*.";
        const string expected = @"See C:\x and *this* and Note:*that*.";
        const string codePath = @"C:\me\.t3";
        var body = new MarkdownBody { SourceText = prose, OpenChatLinksExternally = true };
        var code = new MarkdownBody { SourceText = "\u0060" + codePath + "\u0060 and " + codePath, OpenChatLinksExternally = true };
        var window = new Window { Width = 850, Height = 275, Content = new StackPanel { Children = { body, code } } };
        var browser = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, browser.Add);
        window.Show();
        try
        {
            Pump(115);
            var text = body.GetVisualDescendants().OfType<FindTextBlock>().Single();
            var runs = text.Inlines!.OfType<Run>().ToArray();
            Require(string.Concat(runs.Select(run => run.Text)) == expected &&
                runs.All(run => run.FontWeight != FontWeight.SemiBold) && ThreadFind.VisibleMarkdown(prose) == expected,
                "ordinary escaped stars are literal in native display and search without creating emphasis");
            var codeInline = code.GetVisualDescendants().OfType<FindTextBlock>().Single();
            Require(codeInline.Inlines!.OfType<InlineUIContainer>().Count() == 1 &&
                code.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == codePath) &&
                string.Concat(codeInline.Inlines!.OfType<Run>().Select(run => run.Text)) == " and " + codePath,
                "the same Windows path keeps separators in inline code and ordinary text");
            Require(browser.Count == 0 && !body.GetVisualDescendants().OfType<Button>().Any() &&
                !code.GetVisualDescendants().OfType<InlineFileChip>().Any(), "prose and code do not synthesize actions");
        }
        finally { window.Close(); }
        Console.WriteLine("T3 Markdown pipeline: literal emphasis escapes and Windows display/search agreement.");
    }

    private static void T3NativeFrontmatterMasking()
    {
        const string open = "---\nname: metadata-first\n\nsecond: metadata-second\n";
        const string fence = "\u0060\u0060\u0060";
        const string body = "\n# Skill\n- [ ] item\n\n" + fence + "ts\nconst native = 7;\n" + fence;
        var markdown = new MarkdownBody { OpenChatLinksExternally = true };
        var window = new Window { Width = 900, Height = 420, Content = markdown };
        var browser = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, browser.Add);
        window.Show();
        try
        {
            markdown.SourceText = open;
            Pump(60);
            Require(Visible().Contains("metadata-first", StringComparison.Ordinal) && Visible().Contains("metadata-second", StringComparison.Ordinal),
                "an unclosed leading marker stays ordinary native content across multiple blocks");
            markdown.SourceText += "---";
            Pump(60);
            Require(Visible().Length == 0, "closing during append invalidates previously kept native blocks");
            markdown.SourceText += "-";
            Pump(60);
            Require(Visible().Contains("metadata-first", StringComparison.Ordinal), "a fourth hyphen invalidates an EOF closing delimiter");
            markdown.SourceText = open;
            markdown.SourceText += "---" + body;
            Pump(85);
            var result = Visible();
            Require(!result.Contains("metadata-", StringComparison.Ordinal) && result.Contains("Skill", StringComparison.Ordinal) &&
                result.Contains("item", StringComparison.Ordinal) && result.Contains("const native = 7;", StringComparison.Ordinal) &&
                browser.Count == 0 && ThreadFind.VisibleMarkdownBlocks(markdown.SourceText).SequenceEqual(new[] { "Skill", "item", "const native = 7;" }),
                "native render and search skip only closed leading metadata, retaining heading, task, and fenced code");
            markdown.SourceText = "# A\n---\nnot-leading-visible\n---\n";
            Pump(60);
            Require(Visible().Contains("not-leading-visible", StringComparison.Ordinal), "non-leading markers never mask text");
        }
        finally { window.Close(); }
        Console.WriteLine("T3 frontmatter: native append boundaries, literal malformed markers and shared find scope.");

        string Visible() => string.Join('\n', markdown.GetVisualDescendants().OfType<FindTextBlock>().Select(block =>
            block.Inlines is { Count: > 0 } inlines ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? ""));
    }

    private static void T3NativeMarkdownInertEditorLabelsAndLineBreaks()
    {
        var markdown = new MarkdownBody { OpenChatLinksExternally = true,
            SourceText = "[Prompt](cursor://fixture.invalid/text) [Other](foo://fixture.invalid/resource)" };
        const string source = "first line\nsecond line";
        var plain = new FindTextBlock { ChatPlainText = source };
        var window = new Window { Width = 650, Height = 220, Content = new StackPanel { Children = { markdown, plain } } };
        window.Show();
        try
        {
            Pump(70);
            var visible = markdown.GetVisualDescendants().OfType<FindTextBlock>().Single();
            Require(string.Concat(visible.Inlines!.OfType<Run>().Select(run => run.Text)) == "Prompt Other" &&
                !markdown.GetVisualDescendants().OfType<InlineFileChip>().Any() &&
                !markdown.GetVisualDescendants().OfType<Button>().Any(),
                "unknown and non-file editor destinations are inert labels on existing native controls");
            plain.SelectAll();
            var copy = typeof(FindTextBlock).GetMethod("CopyText",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Require((string?)copy.Invoke(plain, []) == source,
                "selected authored message retains each line break exactly once");
        }
        finally { window.Close(); }
    }

    private static void T3NativeListSelectionCopy()
    {
        var body = new MarkdownBody();
        var window = new Window { Width = 500, Height = 280, Content = body };
        window.Show();
        var select = typeof(MarkdownBody).GetMethod("SelectBlocks",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var copy = typeof(MarkdownBody).GetMethod("CopyBlockSelection",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        try
        {
            Check("10. First\n11. Second\n12. Third\n\nAfter.", 1, 0, 3, 6,
                "11. Second\n12. Third\n\nAfter.");
            Check("1. Install\n2. Configure\n3. Deploy", 1, 0, 2, 6, "2. Configure\n3. Deploy");
            Check("- Install\n- Configure\n- Deploy", 1, 0, 2, 6, "- Configure\n- Deploy");
            Check("- Install\n- Configure\n- Deploy", 1, 3, 1, 9, "figure");
            Check("- [x] Done\n- [ ] Later", 0, 0, 1, 5, "- [x] Done\n- [ ] Later");
        }
        finally { window.Close(); }

        void Check(string source, int first, int start, int last, int end, string expected)
        {
            body.SourceText = source;
            Pump(80);
            select.Invoke(body, [first, start, last, end]);
            Require((string?)copy.Invoke(body, []) == expected,
                "selected native list text carries only each selected item's displayed marker");
        }
    }

    private static void T3SharedMarkdownLists()
    {
        const string fence = "\u0060\u0060\u0060";
        const string raw = "-       **first block**\n\n        [second block](https://fixture.invalid/doc)\n" +
            "- [ ] task\n  - [X] nested\n- " + fence + "ts\n  const value = 1;\n  // - [ ] not a task\n  " + fence + "\nOutside";
        var streamed = new MarkdownBody { OpenChatLinksExternally = true };
        var cold = new MarkdownBody { OpenChatLinksExternally = true };
        var window = new Window { Width = 940, Height = 560, Content = streamed };
        var browser = new List<Uri>();
        ChatBrowserLink.SetLauncher(window, browser.Add);
        window.Show();
        try
        {
            for (var end = 0; end <= raw.Length; end++)
            {
                streamed.SourceText = cold.SourceText = raw[..end];
                Require(ListShape(streamed).SequenceEqual(ListShape(cold)), $"streamed list and cold list match at {end}");
            }
            Pump(110);
            var content = streamed.GetVisualDescendants().ToArray();
            var rows = content.OfType<Grid>().Where(control => control.Classes.Contains("markdownListRow")).ToArray();
            Require(rows.Length == 4 && rows[2].Margin.Left > rows[1].Margin.Left, "existing list nesting remains visually indented");
            var statuses = content.OfType<TextBlock>().Where(control => control.Classes.Contains("markdownTaskState")).ToArray();
            Require(statuses.Length == 2 && statuses[0].Classes.Contains("markdownTaskUnchecked") &&
                statuses[1].Classes.Contains("markdownTaskChecked") && !statuses[0].Focusable && !statuses[1].Focusable,
                "completed and incomplete tasks display read-only state; copied fence marker is not a task");
            Require(content.OfType<Border>().Count(control => control.Classes.Contains("markdownCodeBlock")) == 1 &&
                content.OfType<FindTextBlock>().Any(control => control.Inlines?.OfType<Run>().Any(run =>
                    run.Text == "first block" && run.FontWeight == FontWeight.SemiBold) == true) &&
                content.OfType<Button>().Count(control => control.Classes.Contains("chatWebLink")) == 1 && browser.Count == 0,
                "normal link and bold controls survive recovered paragraphs; only the explicit nested fence is code");
            Require(ThreadFind.VisibleMarkdownBlocks(raw).SequenceEqual(new[] { "first block", "second block", "task", "nested",
                "const value = 1;\n// - [ ] not a task", "Outside" }), "find follows native list order and excludes decoration markers");
        }
        finally { window.Close(); }
        Console.WriteLine("T3 Markdown lists: recovered paragraphs, static task states, native fences, streaming and find.");

        static IEnumerable<string> ListShape(MarkdownBody body) => Controls(body.Content as Control)
            .SelectMany(control => control switch
            {
                Grid row when row.Classes.Contains("markdownListRow") => new[] { $"row:{row.Margin.Left}" },
                Border card when card.Classes.Contains("markdownCodeBlock") => new[] { "code" },
                TextBlock label when label.Classes.Contains("markdownTaskState") => new[] { label.Text ?? "" },
                _ => Array.Empty<string>()
            });
        static IEnumerable<Control> Controls(Control? node)
        {
            if (node is null) yield break;
            yield return node;
            var children = node switch
            {
                Panel panel => panel.Children.OfType<Control>(),
                Border { Child: { } child } => new[] { child }.AsEnumerable(),
                ContentControl { Content: Control child } => new[] { child }.AsEnumerable(),
                _ => Array.Empty<Control>().AsEnumerable()
            };
            foreach (var child in children)
                foreach (var descendant in Controls(child)) yield return descendant;
        }
    }

    private static void T3GithubAlertRendering()
    {
        const string raw = "> [!WARNING]\n>\n> ### A heading\n>\n> And a paragraph.\n\n" +
            "> [!NOTE]\n> **Medium Risk** Changes live transcript routing.\n> [go](https://fixture.invalid/) <script>inert</script>";
        var markdown = new MarkdownBody { OpenChatLinksExternally = true };
        var window = new Window { Width = 800, Height = 410, Content = markdown };
        window.Show();
        try
        {
            var cold = new MarkdownBody { OpenChatLinksExternally = true };
            for (var i = 0; i <= raw.Length; i++)
            {
                markdown.SourceText = raw[..i];
                cold.SourceText = raw[..i];
                Require(Snapshot(markdown).SequenceEqual(Snapshot(cold)), $"incremental alert rendering agrees at offset {i}");
            }
            Pump(120);
            var alerts = markdown.GetVisualDescendants().OfType<Border>().Where(item => item.Classes.Contains("markdownGithubAlert")).ToArray();
            var warning = alerts.Single(item => item.Classes.Contains("markdownGithubAlert-warning"));
            var note = alerts.Single(item => item.Classes.Contains("markdownGithubAlert-note"));
            var warningText = warning.GetVisualDescendants().OfType<FindTextBlock>().ToArray();
            Require(warningText.Length == 2 && warningText[0].Classes.Contains("markdownGithubAlertHeading") &&
                warningText.Select(Displayed).SequenceEqual(new[] { "A heading", "And a paragraph." }),
                "marker-only warning keeps heading and body with generated title outside selectable/search text");
            var noteText = note.GetVisualDescendants().OfType<FindTextBlock>().Single();
            Require(noteText.Inlines!.OfType<Run>().Any(run => run.Text == "Medium Risk" && run.FontWeight == FontWeight.SemiBold) &&
                Displayed(noteText).Contains("Changes live transcript routing.", StringComparison.Ordinal) &&
                Displayed(noteText).Contains("<script>inert</script>", StringComparison.Ordinal) &&
                !note.GetVisualDescendants().OfType<Button>().Any(), "bold sibling retained; links/HTML stay literal");
            Require(alerts.SelectMany(card => card.GetVisualDescendants().OfType<FindTextBlock>()).Select(Displayed)
                .SequenceEqual(ThreadFind.VisibleMarkdownBlocks(raw)), "native and search body text excludes markers and synthetic labels");
        }
        finally { window.Close(); }
        Console.WriteLine("T3 GitHub alerts: native warning heading, streamed note inline weights, find order and inert syntax.");

        static IEnumerable<string> Snapshot(MarkdownBody control) => control.Content is StackPanel panel
            ? panel.Children.OfType<Border>().Where(card => card.Classes.Contains("markdownGithubAlert"))
                .SelectMany(card => ((StackPanel)card.Child!).Children.OfType<FindTextBlock>().Select(Displayed)) : [];

        static string Displayed(FindTextBlock block) => block.Inlines is { Count: > 0 } inlines
            ? string.Concat(inlines.Select(inline => inline switch
            {
                Run run => run.Text,
                LineBreak => "\n",
                _ => ""
            })) : block.Text ?? "";
    }

    private static IEnumerable<string> CalloutText(MarkdownBody control) =>
        control.Content is StackPanel panel
            ? panel.Children.OfType<Border>().Where(border => border.Classes.Contains("transcriptInsight"))
                .SelectMany(border => InsightTextBlocks(border).Select(text => text.Text!))
            : [];

    internal static void NestedInsights()
    {
        const string source = "> quote and lazy opener\n★ Insight ───\n\n  ★ Insight ───\nIntro\n" +
            "> quoted link [x](https://example.invalid/)\n>> nested <script>literal</script>\n" +
            "> ````txt\n> > not a deeper quote\n>   ───\n> ````\n> still in quote\n" +
            "Unquoted\n  ───\n\nAfter";
        var streamed = new MarkdownBody();
        var cold = new MarkdownBody();
        var window = new Window { Width = 740, Height = 530, Content = streamed };
        window.Show();
        try
        {
            for (var end = 0; end <= source.Length; end++)
            {
                streamed.SourceText = cold.SourceText = source[..end];
                Require(CalloutText(streamed).SequenceEqual(CalloutText(cold)), $"nested quote prefix {end} matches cold rendering");
            }
            Pump(90);
            var card = streamed.GetVisualDescendants().OfType<Border>().Single(x => x.Classes.Contains("transcriptInsight"));
            var blocks = InsightTextBlocks(card).ToArray();
            Require(blocks.Select(block => block.Text).SequenceEqual(
                ThreadFind.VisibleMarkdownBlocks(source).Skip(1).SkipLast(1)), "nested native selectable rows match find projection");
            Require(blocks.Length == 5 && card.GetVisualDescendants().OfType<Border>()
                .Count(x => x.Classes.Contains("transcriptInsightQuote")) == 4,
                "explicit conversation quote depths render as native nested rails, including a quoted fenced block");
            Require(blocks[1].Text!.Contains("[x](https://example.invalid/)", StringComparison.Ordinal) &&
                blocks[2].Text!.Contains("<script>literal</script>", StringComparison.Ordinal) &&
                blocks[3].Text!.Contains("> not a deeper quote", StringComparison.Ordinal) &&
                !card.GetVisualDescendants().OfType<Button>().Any(), "nested Markdown links/HTML/fence content stay inert");
        }
        finally { window.Close(); }
        Console.WriteLine("Nested insight: explicit quote rail depths, fence boundaries, inert link/HTML and prefix parity.");
        NativeAgentResultGraphemeHover();
    }

    private static IEnumerable<FindTextBlock> InsightTextBlocks(Control? node) => node switch
    {
        FindTextBlock text => [text],
        Border border => InsightTextBlocks(border.Child),
        StackPanel panel => panel.Children.SelectMany(InsightTextBlocks),
        _ => []
    };
}
