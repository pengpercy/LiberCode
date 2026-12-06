using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ProviderRetryTimeline()
    {
        var temp = Directory.CreateTempSubdirectory("lc-provider-retry-");
        Window? window = null;
        try
        {
            var file = Path.Combine(temp.FullName, "retry.db");
            var codex = new ModelSelection("codex", ProviderDriverKind.Codex, "fixture", "");
            var stamp = DateTimeOffset.UtcNow;
            var retry = new ProviderRetryProgress(3, 5, "stream disconnected: 503 Service Unavailable\n“Unable to connect”", stamp);
            string id;
            using (var engine = new SqliteOrchestrationEngine(file))
            {
                id = engine.CreateThread("fixture", "Fixture", "Retry history", codex).ThreadId;
                engine.AppendTurn(id, "Run", "Partial reply", codex,
                    execution: new(codex, null, null, Status: ThreadStatus.Failed, ProviderRetry: retry));
                engine.AppendTurn(id, "Continue", "All done", codex,
                    execution: new(codex, null, null, ProviderRetry: retry with { Attempt = 1 }));
            }
            using var reopened = new SqliteOrchestrationEngine(file);
            var vm = new MainWindowViewModel(reopened, staticPreview: true) { ActiveThread = reopened.GetThread(id) };
            var timeline = new MessagesTimeline { DataContext = vm };
            window = new Window { Width = 850, Height = 700, Content = timeline };
            window.Show();
            Pump(300);
            var rows = timeline.GetVisualDescendants().OfType<Grid>()
                .Where(x => x.Name == "ProviderRetryRow" && x.IsEffectivelyVisible).ToArray();
            Require(rows.Length == 2, "one persisted retry row per turn, not a duplicate per attempt");
            TextBlock Field(Grid grid, string name) =>
                grid.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == name && x.IsEffectivelyVisible);
            var failed = Field(rows[0], "ProviderRetryLabel");
            Require(failed.Text is "重试 3/5 次后提供方出错" or "Provider error after 3/5 retries",
                "failed row uses the native 3/5, not the maximum or a local retry count");
            Require(Field(rows[0], "ProviderRetryDetail").Text == retry.Detail, "503 explanation is preserved as text and wraps");
            Require(!string.IsNullOrEmpty(Field(rows[0], "ProviderRetryTime").Text), "timestamp is always visible");
            var expected = Application.Current!.RequestedThemeVariant == ThemeVariant.Dark ? "#FB414A" : "#FB2C36";
            Require(failed.Foreground is ISolidColorBrush brush && brush.Color == Color.Parse(expected),
                "failed label uses the theme's T3 red");
            Require(rows[0].GetVisualDescendants().OfType<SymbolIcon>().Single().Stroke is ISolidColorBrush icon &&
                icon.Color == Color.Parse(expected), "error glyph matches the failure label");
            Require(Field(rows[1], "ProviderRetryLabel").Text is "提供方已恢复（1/5 次重试）" or "Provider recovered (1/5 retries)",
                "successful retry does not show an error");
            Require(vm.ActiveTurns.All(row => !row.ShowTerminalStatus && !row.HasTimelineNotices),
                "dedicated retry presentation suppresses duplicate failure notices");
            vm.ActiveTurns[1].IsLive = true;
            Pump(120);
            Require(Field(rows[1], "ProviderRetryLabel").Text is "正在重试提供方（1/5）" or "Retrying provider (1/5)",
                "the same row displays live retry progress without settling");
        }
        finally
        {
            window?.Close();
            temp.Delete(true);
        }
        Console.WriteLine("Provider retries: native count, plain-text details, timestamp, theme, recovery and history");
    }
}
