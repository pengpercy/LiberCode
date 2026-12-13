using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ComposerSlashMenu()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-composer-slash-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "test.db"));
            store.WriteSetting("project.location:fixture", root.FullName);
            var thread = store.CreateThread("fixture", "Fixture", "Slash", Selection);
            var empty = store.CreateThread("fixture", "Fixture", "Empty", Selection);
            store.AppendTurn(thread.ThreadId, "Earlier", "Reply", Selection, execution:
                new(Selection, null, null, "scope", "fixture-session", NativeSessionConfirmed: true, ProviderCompletedAt: DateTimeOffset.UtcNow));
            thread = store.GetThread(thread.ThreadId)!;
            var vm = new MainWindowViewModel(store);
            var provider = new ProviderInstanceInfo(Selection.InstanceId, Selection.Driver, "Offline", "", true, true,
                [new(Selection.ModelId, "Offline", Selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: Path.Combine(root.FullName, "no-cli")));
            typeof(MainWindowViewModel).GetProperty(nameof(vm.Providers))!.SetValue(vm, new[] { provider });
            typeof(MainWindowViewModel).GetProperty("ConfirmComposerSideChat", hidden)!.SetValue(vm,
                (Func<ThreadRecord, Task<bool>>)(_ => Task.FromResult(false)));
            vm.ActiveThread = null;
            vm.ActiveThread = thread;
            var inventory = new ProviderComposerCapabilities([
                new("feedback", "Hidden"), new("clear", "Native clear"), new("plan", "Native plan"), new("review", "Review code"),
                new("design", "duplicate"), new("design", "A skill", true, Scope: "project", DisplayName: "Visual Layout")]);
            typeof(MainWindowViewModel).GetField("_composerInventory", hidden)!.SetValue(vm,
                (vm.SelectedProvider!, root.FullName, DateTimeOffset.UtcNow.AddMinutes(5), Task.FromResult(inventory)));
            var composer = new Composer { DataContext = vm, VerticalAlignment = VerticalAlignment.Bottom };
            var window = new Window { Width = 818, Height = 505, Content = composer };
            window.Show();
            try
            {
                Pump(130);
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var card = composer.FindControl<Border>("InputCard")!;
                var notice = composer.FindControl<Border>("ComposerNotices")!;
                var resume = composer.FindControl<Button>("ContinueNativeCodexButton")!;
                var rows = composer.FindControl<ItemsControl>("SuggestionRows")!;
                void Capture(string suffix)
                {
                    if (Environment.GetEnvironmentVariable("LIBERCODE_SLASH_CAPTURE") is not { } path) return;
                    using var frame = window.CaptureRenderedFrame();
                    frame?.Save(path + suffix + ".png", PngBitmapEncoderOptions.Default);
                }
                Draft("/");
                Capture("-menu");
                var names = vm.ComposerSuggestions.Select(item => item.InsertText).ToArray();
                Require(names.SequenceEqual(["/model", "/side", "/btw", "/clear", "/compact", "/goal", "/usage-limits", "/plan", "/review", "$design"]),
                    $"slash commands use current provider, deduplicated before skills: {string.Join(",", names)}");
                Require(rows.Bounds.Width > card.Bounds.Width - 75 && rows.GetRealizedContainers().Any(), "menu tracks the card width and realizes rows");
                Press(Key.Escape, PhysicalKey.Escape);
                Require(!vm.IsComposerMenuOpen && vm.ComposerText == "/", "Escape leaves the draft alone");
                Draft("/ClEaR");
                Press(Key.Enter, PhysicalKey.Enter);
                Require(vm.HasFreshComposerContext && vm.ComposerText == "" && !vm.IsComposerMenuOpen && !resume.IsEffectivelyVisible,
                    "one Enter arms fresh context without also offering the old session");
                Require(notice.IsEffectivelyVisible && notice.Bounds.Height >= 32 && notice.Bounds.Height <= 38 &&
                    Math.Abs(notice.Bounds.Bottom - card.Bounds.Top) < 1 && Math.Abs(notice.Bounds.Width - card.Bounds.Width + 44) < 1,
                    $"notice docks above the composer: {notice.Bounds}, {card.Bounds}");
                Capture("-clear");
                var banner = composer.FindControl<Grid>("FreshSessionBanner")!;
                var explanation = banner.Children.OfType<TextBlock>().Single();
                var dismiss = composer.FindControl<Button>("KeepCurrentSessionButton")!;
                var wideExplanation = explanation.Bounds;
                window.Width = 432;
                // Apply a real narrow available width even when a headless platform
                // does not report the requested window resize back to layout.
                composer.MaxWidth = 320;
                Pump(90);
                Require(explanation.Bounds.Width < wideExplanation.Width &&
                    explanation.Bounds.Height > wideExplanation.Height &&
                    Math.Abs(notice.Bounds.Bottom - card.Bounds.Top) < 1 &&
                    dismiss.IsEffectivelyVisible && dismiss.IsEffectivelyEnabled &&
                    dismiss.Bounds.Width > 0 && dismiss.Bounds.Right <= banner.Bounds.Width,
                    $"narrow composer wraps and keeps its dismiss button in bounds: {wideExplanation}, {explanation.Bounds}, {dismiss.Bounds}, {banner.Bounds}");
                composer.MaxWidth = double.PositiveInfinity;
                window.Width = 818;
                Pump(90);
                vm.ActiveThread = empty;
                Pump(70);
                Draft("/");
                Require(!vm.HasFreshComposerContext && !vm.ComposerSuggestions.Any(x => x.InsertText is "/compact" or "/clear"), "empty thread has no prior context");
                vm.ActiveThread = thread;
                Pump(70);
                Require(vm.HasFreshComposerContext, "armed state is scoped to the original thread");
                Draft("keep me");
                composer.FindControl<Button>("KeepCurrentSessionButton")!.Command!.Execute(null);
                Pump(60);
                Require(!vm.HasFreshComposerContext && !notice.IsEffectivelyVisible && vm.ComposerText == "keep me" && resume.IsEffectivelyVisible,
                    "dismiss keeps text and restores session actions");
                Draft("/feedback");
                Require(!vm.ComposerSuggestions.Any(x => x.InsertText == "/feedback"), "no feedback command is offered");
                vm.SendPromptCommand.Execute(null);
                Pump(60);
                Require(vm.ComposerText == "/feedback" && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                    "excluded command does not submit to the provider");
                Draft("/bt");
                Press(Key.Tab, PhysicalKey.Tab);
                Require(vm.ComposerText == "/btw ", "side alias completes without dispatch");
                Draft("/plan");
                Press(Key.Enter, PhysicalKey.Enter);
                Require(vm.ComposerText == "/plan " && !vm.IsPlanMode, "provider plan is not intercepted");
                Draft("/skill:visual");
                Press(Key.Enter, PhysicalKey.Enter);
                Require(vm.ComposerText == "$design ", "skill display name searches and inserts the canonical reference");
                Draft("text /");
                Require(vm.ComposerSuggestions.Select(item => item.InsertText).SequenceEqual(["/model", "$design"]), "only model and skills work inline");
                Draft("keep /model");
                Press(Key.Enter, PhysicalKey.Enter);
                Require(vm.IsModelPickerOpen && vm.ComposerText == "keep ", "model menu removes only its trigger");
                vm.IsModelPickerOpen = false;
                Pump(90);
                Draft("/usage-limits");
                Press(Key.Enter, PhysicalKey.Enter);
                Require(vm.ShowComposerUsage && vm.ComposerText == "" && vm.ComposerUsageSummary.Length > 0, "usage opens locally");
                Draft("/clear");
                Press(Key.Tab, PhysicalKey.Tab);
                var runs = (Dictionary<string, CancellationTokenSource>)typeof(MainWindowViewModel).GetField("_liveRuns", hidden)!.GetValue(vm)!;
                using var live = new CancellationTokenSource();
                runs[thread.ThreadId] = live;
                vm.ActiveThread = thread with { Status = ThreadStatus.Running };
                Draft("Next message");
                vm.SendPromptCommand.Execute(null);
                Pump(120);
                Require(!vm.HasFreshComposerContext && !vm.ShowComposerUsage &&
                    store.ReadComposerQueue() is [{ FreshContext: true, Text: "Next message" }] &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 1, "fresh turn is queued durably without steering the old session");
                runs.Remove(thread.ThreadId);

                void Draft(string value)
                {
                    input.Focus();
                    input.Text = value;
                    input.CaretIndex = input.SelectionStart = input.SelectionEnd = value.Length;
                    Pump(110);
                }
                void Press(Key key, PhysicalKey physical)
                {
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                    Pump(90);
                }
            }
            finally { window.Close(); }
        }
        finally { root.Delete(true); }
        Console.WriteLine("Slash menu, session notices, draft preservation and queue isolation passed.");
    }
}
