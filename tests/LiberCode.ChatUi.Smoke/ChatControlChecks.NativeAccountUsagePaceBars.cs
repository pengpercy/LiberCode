using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen apps/mobile-nitro/src/features/usage/limitLabels.test.ts:46
    // (9f92b8bec5b71df0). Native single-account snapshot only, not pooled
    // aggregation, real provider execution or browser/mobile geometry.
    internal static void NativeAccountUsagePaceBars()
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string TrackName = "AccountUsageRemainingTrack";
        const string FillName = "AccountUsageRemainingFill";
        const string TickName = "AccountUsagePaceTick";
        var root = Directory.CreateTempSubdirectory("native-account-usage-pace-bars-");
        var previousCulture = CultureInfo.CurrentCulture;
        var uiText = typeof(SettingsViewModel).Assembly.GetType("LiberCode.ViewModels.UiText")!;
        var previousLanguage = (string)uiText.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        void SetLanguage(string language) => uiText.GetMethod("SetLanguage")!.Invoke(null, [language]);
        Window? owner = null;
        try
        {
            Require(Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }
                    .All(name => Environment.GetEnvironmentVariable(name) is null),
                "account display fixture has no configured credentials, outbound Git or update work");
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            SetLanguage("English");
            var codex = new ProviderInstanceInfo("pace-fixture-local", ProviderDriverKind.Codex, "Local snapshot fixture", "", false, false, []);
            var unsupported = codex with { InstanceId = "pace-fixture-unsupported", Driver = ProviderDriverKind.Claude };
            var settings = new SettingsViewModel([codex, unsupported], [codex, unsupported], new ProviderSetup(root.FullName),
                new ProviderSecrets(Path.Combine(root.FullName, "unused-secrets")), []);
            typeof(SettingsViewModel).GetMethod("BindLocalUsageReader", Hidden)!
                .Invoke(settings, [(Func<LocalUsageSummary>)(() => new(0, 0, 0))]);
            var at = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
            var calls = new ConcurrentQueue<string>();
            var reads = 0;
            Func<ProviderInstanceInfo, CancellationToken, Task<AccountUsageReading>> read = (provider, _) =>
            {
                calls.Enqueue(provider.InstanceId);
                var round = Interlocked.Increment(ref reads);
                Require(provider.InstanceId == codex.InstanceId && round is 1 or 2,
                    "only two explicit reads of the selected synthetic local account are authorized");
                return Task.FromResult(round == 1
                    ? new AccountUsageReading(AccountUsageReadStatus.Ready, at, "•••@snapshot.invalid",
                        [new(AccountUsageWindowKind.Primary, 40, 300, at.AddMinutes(150)),
                         new(AccountUsageWindowKind.Secondary, 0, 300, at.AddMinutes(1)),
                         new(AccountUsageWindowKind.Individual, 0, 300, at.AddMinutes(300))])
                    : new AccountUsageReading(AccountUsageReadStatus.Ready, at, "•••@snapshot.invalid",
                        [new(AccountUsageWindowKind.Primary, null, 300, at.AddMinutes(150)),
                         new(AccountUsageWindowKind.Secondary, 62, null, null),
                         new(AccountUsageWindowKind.Individual, 12.5m, 300, at.AddMinutes(-1))]));
            };
            typeof(SettingsViewModel).GetMethod("BindAccountUsageFixture", Hidden)!.Invoke(settings, [read]);
            settings.OpenPage("Usage");
            var window = new SettingsWindow { DataContext = settings, Width = 990, Height = 850 };
            owner = window;
            window.Show(); window.Activate(); Pump(240);
            var picker = Visible<ComboBox>("AccountUsageProviderPicker");
            var refresh = Visible<Button>("RefreshAccountUsageButton");
            Require(calls.IsEmpty && settings.AccountUsageRows.Count == 0 && !refresh.IsEnabled && !MountedTracks().Any(),
                "opening live Settings > Usage has no account read or speculative quota track");
            SelectByKeys(codex.InstanceId);
            Require(calls.IsEmpty && refresh.IsEnabled, "real native account selection does not read until explicit refresh");
            ActivateRead(1);
            var first = settings.AccountUsageRows.ToArray();
            Require(first.Length == 3 && first.Select(row => row.Value).SequenceEqual(["40% used", "0% used", "0% remaining"]) &&
                first[0].Detail.Contains("50% of window time left at refresh (Usage is below pace)", StringComparison.Ordinal) &&
                first[1].Detail.Contains("0% of window time left at refresh (Usage is below pace)", StringComparison.Ordinal) &&
                first[2].Detail.Contains("100% of window time left at refresh (Usage is ahead of pace)", StringComparison.Ordinal) &&
                first.All(ExistingTextVisible) && Visible<TextBlock>("AccountUsageStatus").Text!.Contains("snapshot.invalid", StringComparison.Ordinal) &&
                calls.SequenceEqual([codex.InstanceId]),
                "native ready account snapshot preflight: actual mounted existing texts retain reported zero, used/remaining and validated window-time labels");
            Console.WriteLine("native account pace bars preflight: real Settings > Usage selection and explicit fixture refresh, three existing ready rows including reported zero, no real provider read");

            WaitFor(() => first.All(row => Part(row, TrackName) is { Bounds.Width: > 180 }),
                "native account pace bars red: ready valid remaining-quota windows must render three actual measured native tracks");
            CheckBar(first[0], .60, .50);
            CheckBar(first[1], 1.00, .02);
            CheckBar(first[2], .00, .98);
            Require(MountedTracks().Count() == 3 && first.All(ExistingTextVisible) && calls.Count == 1,
                "the measured remaining tracks add no account query or replacement of existing text labels");

            ActivateRead(2);
            var second = settings.AccountUsageRows.ToArray();
            Require(second.Length == 3 && second.Select(row => row.Value).SequenceEqual(["Usage not reported", "62% used", "12.5% remaining"]) &&
                second.All(ExistingTextVisible) && second[0].Detail.Contains("Resets at", StringComparison.Ordinal) &&
                second[1].Detail.EndsWith("No verified reset time reported", StringComparison.Ordinal) &&
                second[2].Detail.EndsWith("No verified reset time reported", StringComparison.Ordinal) &&
                second.All(row => !row.Detail.Contains("of window time left", StringComparison.Ordinal)),
                "second explicit snapshot retains unavailable, numeric and expired text without inventing time pace");
            WaitFor(() => Part(second[0], TrackName) is null && Part(second[0], TickName) is null &&
                Part(second[1], TrackName) is { Bounds.Width: > 180 } && Part(second[2], TrackName) is { Bounds.Width: > 180 },
                "unknown percent draws no quota track, valid percent still draws a track without a verified time marker");
            CheckBar(second[1], .38, null);
            CheckBar(second[2], .125, null);
            Require(MountedTracks().Count() == 2 && !first.Any(row => Part(row, TrackName) is not null) &&
                calls.SequenceEqual([codex.InstanceId, codex.InstanceId]),
                "the new snapshot replaces exact predecessor visuals, no retained old marker or additional read");
            SelectByKeys(unsupported.InstanceId);
            WaitFor(() => settings.AccountUsageRows.Count == 0 && !refresh.IsEnabled && !MountedTracks().Any(),
                "unsupported account selection retires all previous native tracks without a query");
            Require(calls.SequenceEqual([codex.InstanceId, codex.InstanceId]),
                "no provider operation invoked beyond the two explicit synthetic reads");
            Console.WriteLine("native account pace bars accepted: real remaining fills 60/100/0 and 38/12.5, 50/2/98-percent tick centers, unknown/expired refusal, old rows retired, no extra account read");

            T Visible<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>()
                .Single(control => control.Name == name && control.IsEffectivelyVisible && control.IsAttachedToVisualTree());
            IEnumerable<Border> MountedTracks() => window.GetVisualDescendants().OfType<Border>().Where(border =>
                border.Name == TrackName && border.IsAttachedToVisualTree() && border.IsEffectivelyVisible);
            Border? Part(AccountUsageWindowRow row, string name) => window.GetVisualDescendants().OfType<Border>().SingleOrDefault(border =>
                border.Name == name && ReferenceEquals(border.DataContext, row) && border.IsAttachedToVisualTree() && border.IsEffectivelyVisible);
            bool ExistingTextVisible(AccountUsageWindowRow row) => window.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                    block.IsAttachedToVisualTree() && block.IsEffectivelyVisible && ReferenceEquals(block.DataContext, row) && block.Text == row.Value) &&
                window.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsAttachedToVisualTree() && block.IsEffectivelyVisible &&
                    ReferenceEquals(block.DataContext, row) && block.Text == row.Detail);
            void CheckBar(AccountUsageWindowRow row, double remaining, double? pace)
            {
                var track = Part(row, TrackName) ?? throw new InvalidOperationException("Missing native remaining quota track.");
                track.BringIntoView(); Pump(130);
                var fill = Part(row, FillName) ?? throw new InvalidOperationException("Missing native remaining quota fill.");
                Require(track.IsVisualAncestorOf(fill) && track.Bounds.Width > 180 && track.Bounds.Height > 0 &&
                    fill.TranslatePoint(default, track) is { } start && Math.Abs(start.X) <= 2 &&
                    Math.Abs(fill.Bounds.Width - (track.Bounds.Width * remaining)) <= 3,
                    "actual native track fill measures only reported remaining percentage " + remaining.ToString(CultureInfo.InvariantCulture));
                if (pace is { } fraction)
                {
                    var tick = Part(row, TickName) ?? throw new InvalidOperationException("Missing verified native time-pace tick.");
                    Require(track.IsVisualAncestorOf(tick) && tick.Bounds.Width > 0 && tick.Bounds.Height > 0 &&
                        tick.TranslatePoint(new Point(tick.Bounds.Width / 2, tick.Bounds.Height / 2), track) is { } center &&
                        center.X > 2 && center.X < track.Bounds.Width - 2 && center.Y >= 0 && center.Y <= track.Bounds.Height &&
                        Math.Abs(center.X - track.Bounds.Width * fraction) <= 3,
                        "actual mounted time-pace tick center is clamped inside remaining quota track at " + fraction.ToString(CultureInfo.InvariantCulture));
                }
                else Require(Part(row, TickName) is null, "no verified time-before-reset means no native pace tick");
            }
            void SelectByKeys(string id)
            {
                var index = Array.FindIndex(picker.Items.Cast<object>().OfType<AccountUsageProviderChoice>().ToArray(), choice => choice.InstanceId == id);
                Require(index >= 0, "the exact account instance is listed by the real native picker");
                picker.BringIntoView(); Pump(100);
                Require(picker.IsEffectivelyVisible && picker.IsEffectivelyEnabled && !picker.IsDropDownOpen &&
                    picker.Focus(NavigationMethod.Tab) && picker.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), picker),
                    "the exact closed native account picker owns real keyboard focus");
                for (var i = 0; i < picker.ItemCount + 1 && picker.SelectedIndex != index; i++)
                {
                    var down = picker.SelectedIndex < index;
                    window.KeyPress(down ? Key.Down : Key.Up, RawInputModifiers.None, down ? PhysicalKey.ArrowDown : PhysicalKey.ArrowUp, null);
                    window.KeyRelease(down ? Key.Down : Key.Up, RawInputModifiers.None, down ? PhysicalKey.ArrowDown : PhysicalKey.ArrowUp, null);
                    Pump(100);
                    Require(!picker.IsDropDownOpen && picker.IsFocused, "the actual closed keyboard selection retains picker ownership");
                }
                Require(picker.SelectedItem is AccountUsageProviderChoice choice && choice.InstanceId == id &&
                    settings.SelectedAccountUsageProvider?.InstanceId == id && picker.SelectedIndex == index,
                    "physical native arrow keys selected the exact account instance");
            }
            void ActivateRead(int round)
            {
                refresh.BringIntoView(); Pump(140);
                Require(refresh.IsEffectivelyVisible && refresh.IsEnabled && refresh.Focus(NavigationMethod.Tab) && refresh.IsFocused,
                    "the actual rendered account read button owns real keyboard focus");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                WaitFor(() => calls.Count == round && !settings.AccountUsageBusy && settings.AccountUsageRows.Count == 3,
                    "one physical Refresh enters the expected synthetic ready snapshot and mounts its rows");
                Pump(140);
            }
        }
        finally
        {
            owner?.Close();
            CultureInfo.CurrentCulture = previousCulture;
            SetLanguage(previousLanguage);
            root.Delete(recursive: true);
        }
    }
}
