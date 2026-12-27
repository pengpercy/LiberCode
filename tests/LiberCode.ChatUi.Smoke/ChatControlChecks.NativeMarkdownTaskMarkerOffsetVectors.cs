using System.Reflection;
using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Two exact frozen pure declarations in markdownTaskList.test.ts:9,15.
    // Reflection only permits the same old fixture to compile without the
    // extracted API. It executes the real production method, not an adapter.
    internal static void NativeMarkdownTaskMarkerOffsetVectors()
    {
        const string markdown = "- [ ] First\n- [x] Second\n";
        const string checkedFirst = "- [x] First\n- [x] Second\n";
        const string uncheckedSecond = "- [ ] First\n- [ ] Second\n";
        const string ordered = "1. [X] Ordered\n";
        const string uncheckedOrdered = "1. [ ] Ordered\n";
        Require(TranscriptMarkdown.SetRenderedTask(markdown, 0, true) == checkedFirst &&
            TranscriptMarkdown.SetRenderedTask(markdown, 1, false) == uncheckedSecond &&
            TranscriptMarkdown.SetRenderedTask(ordered, 0, false) == uncheckedOrdered &&
            TranscriptMarkdown.SetRenderedTask(markdown, 20, true) is null,
            "existing guarded rendered-row caller already edits these exact ordinary task markers");
        Console.WriteLine("markdown task offset preflight: existing guarded rendered-row edits work before checking the exact marker-offset function.");
        var method = typeof(TranscriptMarkdown).GetMethod("SetTaskMarkerChecked",
            BindingFlags.Public | BindingFlags.Static, null, [typeof(string), typeof(int), typeof(bool)], null);
        if (method is null)
            Console.WriteLine("markdown task offset old outcome: rendered-row behavior exists, distinct pure offset contract is absent.");
        Require(method?.ReturnType == typeof(string),
            "markdown task offset API red: exact pure marker-offset edit function is not available");
        Require(Apply(markdown, 2, true) == checkedFirst &&
            Apply(markdown, 14, false) == uncheckedSecond &&
            Apply(ordered, 3, false) == uncheckedOrdered,
            "all three frozen valid offsets and casing produce exact complete strings");
        Console.WriteLine("markdown task offset accepted 1e00b502190cee2b: frozen check at 2, uncheck at 14 and ordered uppercase uncheck at 3.");
        Require(Apply(markdown, 0, true) == markdown &&
            Apply(markdown, 200, true) == markdown,
            "both frozen invalid/stale offsets preserve the exact unchanged string");
        Require(Apply(markdown, -1, true) == markdown &&
            Apply(markdown, int.MaxValue, true) == markdown &&
            Apply("[", 0, true) == "[" && Apply("[?]", 0, true) == "[?]",
            "negative, overflow, short and non-task markers remain unchanged");
        // The pure lexical reducer must never be used as authorization by
        // the existing guarded editable file route.
        Require(TranscriptMarkdown.SetRenderedTask("~~~md\n- [ ] example\n~~~", 1, true) is null &&
            TranscriptMarkdown.SetRenderedTask(markdown, 1, true) is null,
            "existing guarded renderer still rejects fenced and unchanged tasks");
        Console.WriteLine("markdown task offset accepted dabbe013560309a9: frozen offsets 0 and 200 preserve source; negative/overflow/invalid and guarded refusals unchanged.");

        string Apply(string source, int offset, bool done) =>
            (string)method!.Invoke(null, [source, offset, done])!;
    }
}
