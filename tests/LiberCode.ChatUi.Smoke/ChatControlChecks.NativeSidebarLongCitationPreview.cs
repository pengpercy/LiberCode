using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Physical native sidebar navigation and independent disposable SQLite
    // readback only. No provider, command, link activation or send.
    internal static void NativeSidebarLongCitationPreview()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "draft-long-citation", ordinary = "draft-ordinary",
            chopped = "draft-chopped-citation", malformed = "draft-malformed-citation", overBudget = "draft-over-budget-citation",
            shortCitation = "draft-short-citation", scalarThreshold = "draft-scalar-threshold",
            astralTail = "draft-astral-tail", decodedLimit = "draft-decoded-limit";
        const string privateMarker = "[Assistant quote](t3-citation://v1/private-environment/private-thread/private-message?text=";
        const string question = "What should be cached?";
        const string ordinaryText = "Untouched ordinary draft";
        const string shortQuote = "Cache the parsed config per worktree.";
        var quote = string.Concat(Enumerable.Repeat("每个工作树缓存解析配置。", 210));
        var escaped = Uri.EscapeDataString(quote);
        var end = $"&start=0&end={quote.Length}&prefix=&suffix=) {question}";
        var encoded = privateMarker + escaped + end;
        var expected = quote[..96] + "…";
        var shortTail = new string('x', 110_000);
        var shortTailExpected = (shortQuote + " " + question + " " + shortTail)[..96] + "…";
        var astralPrefix = string.Concat(Enumerable.Repeat("\U0001F680", 320));
        var thresholdQuote = new string('汉', 1760);
        var thresholdEncoded = privateMarker + Uri.EscapeDataString(thresholdQuote) +
            $"&start=0&end={thresholdQuote.Length}&prefix=&suffix=) {question}";
        var thresholdBody = astralPrefix + thresholdEncoded;
        var thresholdExpected = string.Concat(Enumerable.Repeat("\U0001F680", 96)) + "…";
        var excessiveQuote = new string('汉', 8001);
        var excessiveEncoded = privateMarker + Uri.EscapeDataString(excessiveQuote) +
            $"&start=0&end={excessiveQuote.Length}&prefix=&suffix=) {question}";
        var astralTailBody = encoded + string.Concat(Enumerable.Repeat("\U0001F680", 130_000));
        // URI and surrounding question are ASCII; the appended rocket
        // graphemes are one scalar and exactly two UTF-16 code units.
        var expectedAstralTransfer = encoded.Length + 2 * (120_000 - encoded.Length);
        var cases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [project] = encoded,
            [ordinary] = ordinaryText,
            [shortCitation] = privateMarker + Uri.EscapeDataString(shortQuote) +
                $"&start=0&end={shortQuote.Length}&prefix=&suffix=) {question} " + shortTail,
            [chopped] = privateMarker + escaped,
            [malformed] = privateMarker + escaped + "%ZZ" + end,
            [overBudget] = privateMarker + new string('x', 120_100) + end,
            [scalarThreshold] = thresholdBody,
            [astralTail] = astralTailBody,
            [decodedLimit] = excessiveEncoded,
        };
        Require(encoded.Length > 16_384 && encoded.Length < 120_000 && quote.Length <= 8_000 &&
            cases[overBudget].Length > 120_000 && 320 + thresholdEncoded.Length < 16_384 &&
            thresholdBody.Length > 16_384 && astralPrefix.Length < 1_024 &&
            excessiveEncoded.Length < 120_000 && excessiveQuote.Length > 8_000 &&
            expectedAstralTransfer is > 120_000 and <= 240_000 && astralTailBody.Length > expectedAstralTransfer,
            "fixture exceeds old encoded cap, distinguishes scalar/UTF16 closing threshold and tests bounded supplementary transfer plus decoded limit");

        using var fixture = new TempInspectorFindDirectory();
        var path = Path.Combine(fixture.Root.FullName, "draft.sqlite");
        using var store = new SqliteOrchestrationEngine(path);
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        foreach (var (id, body) in cases)
        {
            store.WriteSetting("project.location:" + id, fixture.Root.CreateSubdirectory(id).FullName);
            Require(store.WriteProjectComposerDraft(id, body, previousRevision: null) is not null,
                "each fixture is a real independent unsent project draft");
        }
        var thread = store.CreateThread(project, "Fixture", "Ordinary conversation", Selection);
        store.WriteComposerDraft(thread.ThreadId, "Untouched conversation draft");
        var ids = observer.ReadProjectComposerDraftLocations();
        var revisions = cases.ToDictionary(pair => pair.Key,
            pair => observer.ReadProjectComposerDraft(pair.Key)!.Value.Revision, StringComparer.Ordinal);
        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        var window = new MainWindow { Width = 1250, Height = 900, DataContext = vm };
        try
        {
            window.Show(); Pump(250);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var input = composer.FindControl<TextBox>("MessageInput")!;
            var threadButton = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == thread.ThreadId);
            Click(window, threadButton);
            Await(() => vm.ActiveThread?.ThreadId == thread.ThreadId && input.Text == "Untouched conversation draft",
                "actual ordinary conversation selected with separate draft");
            Await(() => cases.Keys.All(id => DraftButton(id) is not null) && HasPreview(ordinary, ordinaryText) &&
                HasPreview(shortCitation, shortTailExpected),
                "mounted unsent project rows and ordinary control preview exist");
            Require(Durable(), "independent SQLite reads every exact source body, revision, stable draft ID and zero turns");
            Console.WriteLine("native sidebar long citation preflight: mounted exact unsent rows, valid long encoded non-ASCII citation and unrelated drafts independently durable");

            Require(HasPreview(project, expected),
                "native sidebar long citation red: valid encoded quote beyond old prefix does not show its exact 96-grapheme preview");
            var previews = observer.ReadProjectDraftSidebarPreviews(cases.Keys, "Quote unavailable");
            Require(previews[project].Preview == expected && previews[ordinary].Preview == ordinaryText &&
                previews[shortCitation].Preview == shortTailExpected &&
                SourceLength(previews[shortCitation]) == 16_384 &&
                SourceLength(previews[project]) == encoded.Length &&
                SourceLength(previews[ordinary]) == ordinaryText.Length &&
                SourceLength(previews[overBudget]) == 120_000 &&
                previews[scalarThreshold].Preview == thresholdExpected &&
                SourceLength(previews[scalarThreshold]) == thresholdBody.Length &&
                previews[astralTail].Preview == expected &&
                SourceLength(previews[astralTail]) == expectedAstralTransfer &&
                previews[decodedLimit].Preview == "Quote unavailable " + question &&
                SourceLength(previews[decodedLimit]) == excessiveEncoded.Length &&
                previews[chopped].Preview == "Quote unavailable" &&
                previews[malformed].Preview == "Quote unavailable " + question &&
                previews[overBudget].Preview == "Quote unavailable",
                "actual bounded SQLite projection decodes long quote, retains exact short-prefix transfer for complete citation with huge tail, and refuses chopped/invalid/over-budget URI");
            // Use the two actual locale labels, not an internal desktop
            // translation API inaccessible to this smoke-test assembly.
            var quoteUnavailable = HasPreview(chopped, "助手引用") ? "助手引用" : "Assistant quote";
            Require(HasPreview(chopped, quoteUnavailable) && HasPreview(malformed, quoteUnavailable + " " + question) &&
                HasPreview(overBudget, quoteUnavailable) && HasPreview(decodedLimit, quoteUnavailable + " " + question) &&
                HasPreview(scalarThreshold, thresholdExpected) && HasPreview(astralTail, expected) && cases.Keys.All(id =>
                    AutomationProperties.GetName(DraftButton(id)!) is { } name && !name.Contains("t3-citation", StringComparison.Ordinal) &&
                    !name.Contains("private-thread", StringComparison.Ordinal)),
                "actual mounted inaccessible/invalid/over-budget previews never show raw URI or private identifiers");
            Click(window, DraftButton(project)!);
            Await(() => vm.ActiveThread is null && vm.DraftProject?.Id == project && input.Text == encoded &&
                HasPreview(project, expected), "actual long preview navigation restores exact authored source, not display excerpt");
            Click(window, DraftButton(ordinary)!);
            Await(() => vm.ActiveThread is null && vm.DraftProject?.Id == ordinary && input.Text == ordinaryText &&
                HasPreview(project, expected), "ordinary unsent project remains isolated from long quote");
            Click(window, DraftButton(project)!);
            Await(() => vm.ActiveThread is null && vm.DraftProject?.Id == project && input.Text == encoded && Durable(),
                "reopening same stable long draft preserves complete source, all revisions and unrelated drafts");
            Console.WriteLine("native sidebar long citation preview accepted: exact bounded non-ASCII quote, short-prefix and supplementary-scalar transfer, malformed/chopped/over-budget fallback, physical draft navigation and unchanged independent SQLite");

            Button? DraftButton(string id) => sidebar.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                button.Name == "SidebarDraftRow" && button.IsEffectivelyVisible &&
                button.DataContext is SidebarProjectDraftRow row && row.Project.Id == id && row.DraftId == ids[id]);
            bool HasPreview(string id, string value) => DraftButton(id) is { } button &&
                AutomationProperties.GetName(button) is { } name && name.StartsWith(value + ", ", StringComparison.Ordinal) &&
                button.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == value);
            bool Durable() => cases.All(pair =>
                observer.ReadProjectComposerDraft(pair.Key) is { } draft && draft.Body == pair.Value &&
                draft.Revision == revisions[pair.Key]) &&
                observer.ReadProjectComposerDraftLocations().OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .SequenceEqual(ids.OrderBy(pair => pair.Key, StringComparer.Ordinal)) &&
                observer.GetThread(thread.ThreadId)?.Turns.Count == 0 &&
                observer.ReadComposerDraft(thread.ThreadId) == "Untouched conversation draft" &&
                observer.ReadComposerQueue().Count == 0;
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
        }
        static int SourceLength(ProjectDraftSidebarSnapshot snapshot) =>
            (int)(typeof(ProjectDraftSidebarSnapshot).GetProperty("SourceLength", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(snapshot)
                ?? throw new InvalidOperationException("Bounded source-length metadata is missing."));
        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 300 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }
}
