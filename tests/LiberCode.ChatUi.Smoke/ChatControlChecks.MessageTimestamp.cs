using System.Globalization;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void MessageTimestampPresentation()
    {
        var previous = CultureInfo.CurrentCulture;
        var uiText = typeof(SettingsViewModel).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var previousLanguage = (string)uiText.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!
            .GetValue(null)!;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
        try
        {
            var now = DateTimeOffset.Now;
            var oldDay = new DateTime(now.Year - 1, 3, 5, 15, 7, 0);
            var today = now.Date.AddHours(12);
            DateTimeOffset LocalInput(DateTime time) => new(time, TimeZoneInfo.Local.GetUtcOffset(time));
            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("message-clock", "Fixture", "Message clock", Selection);
            engine.AppendTurn(thread.ThreadId, "Before", "Today", Selection,
                execution: new(Selection, null, null, UserMessageAt: LocalInput(oldDay)),
                workLog: new(LocalInput(oldDay).ToString("O"), 100, [], "Today",
                    AssistantUpdatedAt: LocalInput(today).ToString("O")));

            var vm = new MainWindowViewModel(engine, staticPreview: true) { ActiveThread = engine.GetThread(thread.ThreadId) };
            var language = vm.Settings.VisibleGroups.SelectMany(group => group.Pages).Single(page => page.Name == "General")
                .Cards.SelectMany(card => card.Rows).Single(row => row.Name == "语言");
            language.Value = "English";
            language.Value = "跟随系统";
            var timeline = new MessagesTimeline { DataContext = vm };
            var window = new Window { Width = 900, Height = 500, Content = timeline };
            window.Show();
            try
            {
                Pump(220);
                string? TextIn(string group) => timeline.GetVisualDescendants().OfType<StackPanel>()
                    .Single(panel => panel.Classes.Contains(group)).GetVisualDescendants().OfType<TextBlock>().Single().Text;
                var sentTime = TextIn("userMessageActions");
                var assistantTime = TextIn("assistantActions");
                Require(sentTime == FormattableString.Invariant($"5/3/{oldDay.Year} 15:07") && assistantTime == "12:00",
                    $"actual user and assistant message actions use viewer date and clock: [{sentTime}], [{assistantTime}]");
                language.Value = "English";
                Pump(120);
                Require(TextIn("userMessageActions") == FormattableString.Invariant($"3/5/{oldDay.Year} 15:07") &&
                    TextIn("assistantActions") == "12:00",
                    "explicit app language updates existing bound dates while retaining the viewer's 24-hour preference");
            }
            finally { window.Close(); }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            uiText.GetMethod("SetLanguage")!.Invoke(null, [previousLanguage]);
        }
    }
}
