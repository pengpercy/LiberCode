using System.Reflection;
using LiberCode.Core.Orchestration;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen packages/client-runtime/src/modelSearch.test.ts:6.
    // Invoke the existing production score and tokenizer, not a duplicated
    // match formula or a within-one-query rank substitute.
    internal static void NativeModelScoreFrozen6()
    {
        const BindingFlags hidden = BindingFlags.Static | BindingFlags.NonPublic;
        var tokens = typeof(ModelPickerSearch).GetMethod("Tokens", hidden)!;
        var score = typeof(ModelPickerSearch).GetMethod("Score", hidden)!;
        var model = new ModelPickerSearch.Fields("Claude Opus 4.7", "opencode", "opencode",
            SubProvider: "GitHub Copilot");
        const string exactQuery = "copilot opus";
        const string fuzzyQuery = "coplt op";
        int? Score(string query)
        {
            var terms = (string[])tokens.Invoke(null, [query])!;
            return score.Invoke(null, [model, terms]) is int value ? value : null;
        }

        var exact = Score(exactQuery);
        var fuzzy = Score(fuzzyQuery);
        Require(exact is not null && fuzzy is not null,
            "both frozen exact and fuzzy queries have actual native production scores");
        Require(exact.GetValueOrDefault() < fuzzy.GetValueOrDefault(),
            "actual exact token score is strictly less than fuzzy score for the same frozen model");
        // The public ranking entry point also consumes this scorer; the
        // model remains the exact original catalog object for both queries.
        Require(ReferenceEquals(ModelPickerSearch.Rank(new[] { model }, exactQuery, item => item).Single(), model) &&
            ReferenceEquals(ModelPickerSearch.Rank(new[] { model }, fuzzyQuery, item => item).Single(), model) &&
            Score("unrelated") is null &&
            !ModelPickerSearch.Rank(new[] { model }, "unrelated", item => item).Any(),
            "actual native model picker admits both exact frozen queries and refuses no match");
        Console.WriteLine($"Native model score diagnostic: exact={exact.GetValueOrDefault()}; fuzzy={fuzzy.GetValueOrDefault()}.");
        Console.WriteLine("Native model score frozen :6 accepted: both exact and fuzzy same-model scores exist, exact is strictly lower, production rank accepts both.");
    }
}
