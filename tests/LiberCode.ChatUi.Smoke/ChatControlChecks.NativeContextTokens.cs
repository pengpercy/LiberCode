using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeContextTokens()
    {
        var priorCulture = CultureInfo.CurrentCulture;
        var ui = typeof(SettingsViewModel).Assembly.GetType("LiberCode.ViewModels.UiText", true)!;
        var priorLanguage = ui.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null);
        var root = Directory.CreateTempSubdirectory("native-context-tokens-");
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var db = Path.Combine(root.FullName, "context.db");
            const string session = "70cd36ea-804c-4d12-aaa1-cee2312067e8";
            var selection = new ModelSelection("fixture", ProviderDriverKind.Claude, "inert", "default");
            using var wire = JsonDocument.Parse("""
                {"type":"assistant","session_id":"70cd36ea-804c-4d12-aaa1-cee2312067e8",
                 "message":{"usage":{"input_tokens":999999,"iterations":[
                    {"type":"message","input_tokens":100,"cache_read_input_tokens":1000,"output_tokens":50},
                    {"type":"advisor","input_tokens":800000}]}}}
                """);
            var parser = typeof(ClaudeCliDriver).Assembly.GetType("LiberCode.Providers.ClaudeTokenAccounting")!
                .GetMethod("Context", BindingFlags.NonPublic | BindingFlags.Static)!;
            var sample = (ClaudeContextSnapshot)parser.Invoke(null,
                [wire.RootElement, session, DateTimeOffset.UtcNow])!;
            var execution = new TurnExecutionInfo(selection, null, null, SessionScope: "local",
                SessionId: session, NativeSessionConfirmed: true,
                ClaudeUsage: new(ClaudeUsageStatus.Complete, true, InputTokens: 500000, OutputTokens: 1000))
                { ClaudeContext = sample };
            string id;
            using (var store = new SqliteOrchestrationEngine(db))
            {
                id = store.CreateThread("context", "Fixture", "Context display", selection).ThreadId;
                store.AppendTurn(id, "Other", "Unmatched", selection, execution: execution with { SessionId = "different" });
                store.AppendTurn(id, "Current", "Measured", selection, execution: execution);
            }
            using var saved = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var thread = saved.GetThread(id)!;
            Require(thread.Turns.Last().Execution?.ClaudeContext?.UsedTokens == 1150,
                "the main assistant usage survives SQLite independently from terminal billing");
            var vm = new MainWindowViewModel(saved, staticPreview: true) { ActiveThread = thread };
            var language = vm.Settings.VisibleGroups.SelectMany(group => group.Pages).Single(page => page.Name == "General")
                .Cards.SelectMany(card => card.Rows).Single(row => row.Name == "语言");
            language.Value = "跟随系统";
            language.Value = "English";
            var timeline = new MessagesTimeline { DataContext = vm };
            var window = new Window { Width = 510, Height = 680, Content = timeline };
            window.Show();
            try
            {
                Pump(320);
                StackPanel Rail(string reply) => timeline.GetVisualDescendants().OfType<StackPanel>()
                    .Single(row => row.Classes.Contains("assistantActions") &&
                        row.DataContext is ChatTurnViewModel model && model.AssistantMessage == reply);
                var rail = Rail("Measured");
                window.MouseMove(Center(rail.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("assistantResponse")), window));
                Pump(330);
                Require(rail.IsEffectivelyVisible && rail.Opacity > .95, "the native reply hover actions are visible");
                var label = rail.GetVisualDescendants().OfType<TextBlock>().Single();
                Require(label.Text == ((ChatTurnViewModel)rail.DataContext!).AssistantTimestamp + " · Context window 1.2k tokens",
                    "the native reply shows its own compact context measurement beside the timestamp");
                var other = Rail("Unmatched");
                Require(other.GetVisualDescendants().OfType<TextBlock>().Single().Text ==
                    ((ChatTurnViewModel)other.DataContext!).AssistantTimestamp,
                    "neither a foreign session measurement nor billable totals appear as context");
                language.Value = "跟随系统";
                Pump(190);
                Require(Rail("Measured").GetVisualDescendants().OfType<TextBlock>().Single().Text?
                    .EndsWith(" 1,2k tokens", StringComparison.Ordinal) == true,
                    "a mounted reply switches to the system decimal separator");
                Require(saved.GetThread(id)!.Turns.Count == 2, "viewing context does not create a new turn");
            }
            finally { window.Close(); }
        }
        finally
        {
            CultureInfo.CurrentCulture = priorCulture;
            ui.GetMethod("SetLanguage")!.Invoke(null, [priorLanguage]);
            root.Delete(recursive: true);
        }
        Console.WriteLine("Native context usage: assistant iteration -> SQLite -> hover, 1.2k / 1,2k, foreign report hidden.");
    }
}
