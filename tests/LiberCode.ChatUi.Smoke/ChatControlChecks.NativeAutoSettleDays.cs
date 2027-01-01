using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private const string AutoSettleFixtureKey = "desktop.sidebar.auto-settle-policy.v1";

    // Frozen SettingsPanels.logic.test.ts:14, actual mounted native Threads
    // settings, independent durable readback and physical input. The old
    // host reaches the same real mounted-control preflight. The saved 14
    // is created by the actual explicit enable and interval edit controls.
    internal static void NativeAutoSettleDaysFrozen14()
    {
        using var fixture = new AutoSettleSettingsFixture();
        string? committed = null;
        fixture.Visit("7", false, surface =>
        {
            var saved = fixture.EnableAndSet14(surface);
            var original = fixture.Read();
            foreach (var draft in new[] { "1", "", "3", "30" })
            {
                surface.Type(draft);
                // Drive actual dispatcher timers too, rather than only rendering.
                using (var dwell = new CancellationTokenSource(TimeSpan.FromMilliseconds(600)))
                    Dispatcher.UIThread.MainLoop(dwell.Token);
                fixture.Unchanged(saved, 2, "intermediate physical draft never submits even after a pause");
            }

            surface.Key(Key.Enter, PhysicalKey.Enter);
            WaitFor(() => fixture.Raw != saved && fixture.Writes == 3 &&
                fixture.Read().Days == 30 && surface.Days.Text == "30",
                "actual Enter commits the complete 30-day edit exactly once");
            committed = fixture.Raw;
            Require(fixture.Read().Epoch == original.Epoch &&
                fixture.Read().Revision != original.Revision,
                "editing the interval preserves enrollment and creates a new receipt");

            // Neither the repeated key nor the subsequent real focus loss can
            // create another write, including a same-value UPDATE.
            surface.Key(Key.Enter, PhysicalKey.Enter);
            surface.Blur();
            fixture.Unchanged(committed, 3, "repeat Enter and blur submit nothing");
            Require(surface.Days.Text == "30", "confirmed native draft stays synchronized");
        });
        fixture.Visit("30", true, _ =>
            fixture.Unchanged(committed, 3, "reopening shows the exact confirmed 30-day value"));
        fixture.AssertOtherState();
        Console.WriteLine("Native auto-settle days frozen :14 accepted: physical 1/empty/3/30, zero intermediate writes, one Enter commit, repeat/blur/reopen unchanged.");
    }

    // Frozen :26 invalid values (the entire each vector), plus genuine
    // native cancel, preedit guards, independently changed receipt, explicit
    // opt-in and persisted opt-out. Tests use no user conversation database.
    internal static void NativeAutoSettleDaysInvalid26AndGuards()
    {
        using (var fixture = new AutoSettleSettingsFixture())
        {
            fixture.Visit("7", false, surface =>
            {
                var saved = fixture.EnableAndSet14(surface);
                foreach (var draft in new[] { "", "0", "91", "1.5", "abc" })
                {
                    surface.Type(draft);
                    fixture.Unchanged(saved, 2, "invalid draft remains unsubmitted while typing");
                    surface.Key(Key.Enter, PhysicalKey.Enter);
                    WaitFor(() => surface.Days.Text == "14", "invalid physical Enter restores saved 14");
                    fixture.Unchanged(saved, 2, "invalid Enter causes no write");
                }

                surface.Type("91");
                surface.Blur();
                WaitFor(() => surface.Days.Text == "14", "invalid blur restores saved 14");
                fixture.Unchanged(saved, 2, "invalid blur causes no write");

                surface.Type("3");
                surface.Key(Key.Escape, PhysicalKey.Escape);
                WaitFor(() => surface.Window.IsVisible && surface.Days.Text == "14",
                    "dirty Escape cancels and keeps native settings open");
                surface.Blur();
                fixture.Unchanged(saved, 2, "dirty Escape followed by blur does not commit");
                Console.WriteLine("Native auto-settle days frozen :26 vector: all five invalid drafts restore 14; invalid blur and dirty Escape preserve zero writes.");

                // Use the real TextPresenter of the mounted native field to
                // exercise the preedit guard. This is not a claim of OS IME.
                surface.Type("30");
                var presenter = surface.Days.GetVisualDescendants().OfType<TextPresenter>().Single();
                foreach (var key in new[] { Key.Enter, Key.Escape })
                {
                    presenter.PreeditText = "未确定";
                    surface.Key(key, key == Key.Enter ? PhysicalKey.Enter : PhysicalKey.Escape);
                    Require(surface.Window.IsVisible && surface.Days.Text == "30",
                        "preedit Enter/Escape does not commit or cancel the native draft");
                    fixture.Unchanged(saved, 2, "preedit key does not write policy");
                }
                presenter.PreeditText = "";
                foreach (var key in new[] { Key.ImeProcessed, Key.DeadCharProcessed })
                {
                    surface.Key(key, default);
                    Require(surface.Days.Text == "30", "processed/dead key preserves the draft");
                    fixture.Unchanged(saved, 2, "processed/dead keys do not write policy");
                }
                surface.Key(Key.Escape, PhysicalKey.Escape);
                surface.Blur();
                fixture.Unchanged(saved, 2, "ordinary post-preedit cancellation writes nothing");

                // Same visible days under a different durable revision
                // cannot authorize a stale window (A-B-A/peer guard).
                surface.Type("31");
                var renewed = fixture.PeerChangeDays(15);
                Require(fixture.Read().Days == 15, "real peer CAS changes the current interval");
                renewed = fixture.PeerChangeDays(14);
                fixture.Unchanged(renewed, 4, "independent peer owns the fresh A-B-A receipt");
                Require(renewed != saved, "same visible 14 days have a different durable revision");
                surface.Key(Key.Enter, PhysicalKey.Enter);
                surface.Blur();
                fixture.Unchanged(renewed, 4, "stale native window cannot erase peer revision");

                // A subsequent valid blur on a refreshed/reopened editor is
                // tested below, so refusal is not an inert editor.
                Console.WriteLine("Native auto-settle days guard: mounted preedit and sentinel keys guarded; same-visible-value peer revision survived stale Enter/blur.");
            });
            fixture.Visit("14", true, surface =>
            {
                var confirmed = fixture.Raw;
                surface.Type("30");
                fixture.Unchanged(confirmed, 4, "reopened edit only updates the draft");
                surface.Blur();
                WaitFor(() => fixture.Writes == 5 && fixture.Read().Days == 30 && surface.Days.Text == "30",
                    "explicit editing completion by physical focus loss commits once");
            });
            fixture.AssertOtherState();
        }

        using (var fixture = new AutoSettleSettingsFixture())
        {
            string? enabled = null, disabled = null;
            fixture.Visit("7", false, surface =>
            {
                fixture.Unchanged(null, 0, "missing policy is off and mounting does not enable or persist it");
                var before = DateTimeOffset.UtcNow;
                surface.Press(surface.Toggle);
                WaitFor(() => surface.Toggle.IsChecked == true && surface.Days.IsEffectivelyEnabled &&
                    fixture.Writes == 1 && fixture.Read().Days == 7,
                    "actual explicit toggle activates the seven-day setting once");
                enabled = fixture.Raw;
                var after = DateTimeOffset.UtcNow;
                Require(DateTimeOffset.TryParse(fixture.Read().Epoch, out var epoch) &&
                    epoch >= before && epoch <= after,
                    "first explicit enable enrolls now, never retroactively");
                surface.Press(surface.Toggle);
                WaitFor(() => surface.Toggle.IsChecked == false && !surface.Days.IsEffectivelyEnabled &&
                    fixture.Writes == 2 && fixture.Read().Days is null && fixture.Read().Epoch is null,
                    "actual explicit disable retires the enrollment and writes off once");
                disabled = fixture.Raw;
                Require(disabled != enabled, "disabling has a distinct receipt");
            });
            fixture.Visit("7", false, _ =>
                fixture.Unchanged(disabled, 2, "reopened opt-out remains off and does not write"));
            fixture.AssertOtherState();
            Console.WriteLine("Native auto-settle days guard: absent default off; physical explicit enable enrolls now, explicit disable and reopen stay off.");
        }
        Console.WriteLine("Native auto-settle days frozen :26 and guards accepted: physical invalid/cancel/preedit/peer/blur, exact opt-in/off receipts, zero unrelated conversation activity.");
    }

    private sealed class AutoSettleSettingsFixture : IDisposable
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        private const string WitnessKey = "fixture.auto-settle.unrelated";
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("native-auto-settle-days-");
        private readonly string _database;
        internal SqliteOrchestrationEngine Peer { get; }
        internal string? Raw => Peer.ReadSetting(AutoSettleFixtureKey);
        internal int Writes => Convert.ToInt32(AuditSql("SELECT count(*) FROM fixture_policy_writes;"));

        internal AutoSettleSettingsFixture()
        {
            _database = Path.Combine(_root.FullName, "fixture.sqlite");
            using (var store = new SqliteOrchestrationEngine(_database))
            {
                store.WriteSetting("providers.enableUpdateChecks", "false");
                store.WriteSetting("providers.configured", "[]");
                store.WriteSetting(WitnessKey, "untouched");
            }
            AuditSql("""
                CREATE TABLE fixture_policy_writes (event TEXT NOT NULL);
                CREATE TRIGGER fixture_policy_insert AFTER INSERT ON app_settings
                    WHEN NEW.key = 'desktop.sidebar.auto-settle-policy.v1' BEGIN
                    INSERT INTO fixture_policy_writes VALUES('insert');
                END;
                CREATE TRIGGER fixture_policy_update AFTER UPDATE ON app_settings
                    WHEN NEW.key = 'desktop.sidebar.auto-settle-policy.v1' BEGIN
                    INSERT INTO fixture_policy_writes VALUES('update');
                END;
                CREATE TRIGGER fixture_policy_delete AFTER DELETE ON app_settings
                    WHEN OLD.key = 'desktop.sidebar.auto-settle-policy.v1' BEGIN
                    INSERT INTO fixture_policy_writes VALUES('delete');
                END;
                """);
            Peer = SqliteOrchestrationEngine.OpenCurrentSchema(_database);
        }

        internal void Visit(string days, bool enabled, Action<AutoSettleSettingsSurface> exercise)
        {
            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(_database);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", Hidden)!.Invoke(vm.Settings, null);
            var main = new MainWindow { Width = 1120, Height = 800, DataContext = vm };
            var window = new SettingsWindow { Width = 1120, Height = 840, DataContext = vm.Settings };
            main.Show(); window.Show(main); window.Activate();
            try
            {
                vm.Settings.OpenPage("Threads");
                WaitFor(() => window.IsActive && vm.Settings.SelectedPage?.Name == "Threads" &&
                    window.FindControl<TextBox>("SettingsSearch") is not null,
                    "actual native Threads settings page mounted");
                Require(vm.Providers.Count == 0 && Peer.ListThreads().Count == 0,
                    "fixture is account-free, with no conversation rows");
                Console.WriteLine("Native auto-settle settings preflight: actual Threads page, durable synthetic policy and independent write witness.");
                var surface = new AutoSettleSettingsSurface(window);
                if (surface.Find<ToggleSwitch>("AutoSettlePolicyToggle") is null ||
                    surface.Find<TextBox>("AutoSettleDaysInput") is null)
                    Console.WriteLine("Native auto-settle settings old outcome: mounted Threads has no explicit policy toggle and inactivity-days field.");
                Require(surface.Find<ToggleSwitch>("AutoSettlePolicyToggle") is not null &&
                    surface.Find<TextBox>("AutoSettleDaysInput") is not null,
                    "native auto-settle settings red: actual Threads must expose explicit policy toggle and inactivity-days field");
                WaitFor(() => surface.Toggle.IsChecked == enabled && surface.Days.Text == days &&
                    surface.Days.IsEffectivelyEnabled == enabled,
                    "persisted policy appears at the native toggle and days input");
                exercise(surface);
            }
            finally
            {
                if (window.IsVisible) window.Close();
                main.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", Hidden)!.Invoke(vm, null);
            }
        }

        internal string EnableAndSet14(AutoSettleSettingsSurface surface)
        {
            Unchanged(null, 0, "default setting is absent and off before explicit enrollment");
            surface.Press(surface.Toggle);
            WaitFor(() => surface.Toggle.IsChecked == true && surface.Days.IsEffectivelyEnabled &&
                Writes == 1 && Read().Days == 7, "physical explicit enable enrolls the fixture at seven days");
            var enrollment = Read();
            surface.Type("14");
            surface.Key(Key.Enter, PhysicalKey.Enter);
            surface.Blur();
            WaitFor(() => Writes == 2 && Read().Days == 14 && surface.Days.Text == "14",
                "actual physical setup commits the saved 14 days once");
            Require(enrollment.Epoch == Read().Epoch && enrollment.Revision != Read().Revision,
                "setup changes interval but retains first explicit enrollment");
            return Raw!;
        }

        internal string PeerChangeDays(int days)
        {
            var raw = Raw ?? throw new InvalidOperationException("Expected a confirmed policy.");
            var previous = Read();
            var next = FormattableString.Invariant(
                $"{{\"days\":{days},\"enrolledAtUtc\":\"{previous.Epoch}\",\"revision\":\"{Guid.NewGuid():N}\"}}");
            // The public CAS is used, not a generic raw write. Lookup by
            // name keeps the mounted old-host regression compile-compatible.
            // It runs only after the visible new settings preflight.
            var write = typeof(SqliteOrchestrationEngine).GetMethod("TryWriteAutoSettlePolicy",
                BindingFlags.Instance | BindingFlags.Public, null, [typeof(string), typeof(string)], null);
            Require(write?.Invoke(Peer, [raw, next]) is true && Raw == next,
                "actual independent policy CAS publishes the exact next receipt");
            return next;
        }

        internal (int? Days, string? Epoch, string Revision) Read()
        {
            using var doc = JsonDocument.Parse(Raw ?? throw new InvalidOperationException("Expected durable policy."));
            var root = doc.RootElement;
            return (root.GetProperty("days").ValueKind == JsonValueKind.Null ? null : root.GetProperty("days").GetInt32(),
                root.GetProperty("enrolledAtUtc").GetString(), root.GetProperty("revision").GetString()!);
        }

        internal void Unchanged(string? raw, int writes, string reason) =>
            Require(string.Equals(Raw, raw, StringComparison.Ordinal) && Writes == writes, reason);

        internal void AssertOtherState() => Require(Peer.ReadSetting(WitnessKey) == "untouched" &&
            Peer.ReadSetting("providers.configured") == "[]" &&
            Peer.ListThreads().Count == 0 && Peer.ReadComposerQueue().Count == 0,
            "only mapped setting changed; unrelated sentinel and conversation/queue state preserved");

        private object? AuditSql(string sql)
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = _database,
                Pooling = false,
                Mode = SqliteOpenMode.ReadWrite
            }.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            return cmd.ExecuteScalar();
        }

        public void Dispose()
        {
            Peer.Dispose();
            _root.Delete(recursive: true);
        }
    }

    private sealed class AutoSettleSettingsSurface(SettingsWindow window)
    {
        internal SettingsWindow Window => window;
        internal TextBox Days => Find<TextBox>("AutoSettleDaysInput")!;
        internal ToggleSwitch Toggle => Find<ToggleSwitch>("AutoSettlePolicyToggle")!;
        internal T? Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>()
            .SingleOrDefault(control => control.Name == name && control.IsEffectivelyVisible);

        internal void Type(string draft)
        {
            var input = Days;
            Press(input);
            WaitFor(() => input.IsFocused, "actual mounted inactivity-days input owns keyboard");
            var modifier = ClipboardModifier(Avalonia.Input.Key.C);
            window.KeyPress(Avalonia.Input.Key.A, modifier, PhysicalKey.A, null);
            window.KeyRelease(Avalonia.Input.Key.A, modifier, PhysicalKey.A, null);
            if (draft.Length == 0)
                Key(Avalonia.Input.Key.Back, PhysicalKey.Backspace);
            else
            {
                window.Clipboard!.SetTextAsync(draft).GetAwaiter().GetResult();
                modifier = ClipboardModifier(Avalonia.Input.Key.V);
                window.KeyPress(Avalonia.Input.Key.V, modifier, PhysicalKey.V, null);
                window.KeyRelease(Avalonia.Input.Key.V, modifier, PhysicalKey.V, null);
            }
            WaitFor(() => input.Text == draft && input.IsFocused, "actual physical edit retains the intermediate text");
        }

        internal void Key(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            if (window.IsVisible) window.KeyRelease(key, RawInputModifiers.None, physical, null);
            Pump(80);
        }

        internal void Blur()
        {
            var search = window.FindControl<TextBox>("SettingsSearch")!;
            Press(search);
            WaitFor(() => search.IsFocused && !Days.IsKeyboardFocusWithin, "physical pointer moves focus away from days field");
        }

        internal void Press(Control control)
        {
            window.Activate(); control.BringIntoView();
            Point? hit = null;
            WaitFor(() =>
            {
                if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled || !window.IsActive) return false;
                foreach (var y in new[] { .5, .25, .75 })
                foreach (var x in new[] { .5, .25, .75 })
                {
                    if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), window) is not { } point ||
                        point.X < 0 || point.Y < 0 || point.X >= window.ClientSize.Width || point.Y >= window.ClientSize.Height) continue;
                    if (window.InputHitTest(point) is Visual actual &&
                        (ReferenceEquals(actual, control) || control.IsVisualAncestorOf(actual)))
                    { hit = point; return true; }
                }
                return false;
            }, "actual mounted native settings control owns pointer hit");
            var target = hit ?? throw new InvalidOperationException("Expected mounted settings control.");
            window.MouseMove(target);
            window.MouseDown(target, MouseButton.Left);
            window.MouseUp(target, MouseButton.Left);
            Pump(80);
        }
    }
}
