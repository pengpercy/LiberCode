using System.ComponentModel;
using System.Collections.Specialized;
using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLocalProviderLastChecked()
    {
        // Exact ordinary local missing executable observation, not a fake
        // successful provider, no process, model feed, login or remote probe.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string key = "providers.configured";
        using var directory = new TempInspectorFindDirectory();
        var root = directory.Root.FullName;
        var absent = Path.Combine(root, "missing-cli");
        var id = "freshness-local-fixture";
        var local = new ProviderInstanceInfo(id, ProviderDriverKind.Claude, "Local missing fixture",
            "", false, false, [], new(BinaryPath: absent));
        var invalid = local with { Configuration = local.Configuration! with { LaunchArguments = "'" } };
        var remote = local with { InstanceId = "metadata-peer", Configuration = local.Configuration! with
            { RemoteHost = "metadata-only.invalid", LaunchArguments = "'" } };
        var credentialDirectory = Path.Combine(root, "empty-credentials");
        using var store = new SqliteOrchestrationEngine(Path.Combine(root, "settings.db"));
        using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(store.DatabasePath);
        var original = JsonSerializer.Serialize(new List<ProviderInstanceInfo> { local }, LiberCodeJsonContext.Default.ListProviderInstanceInfo);
        store.WriteSetting(key, original);
        using var observedMissing = new ManualResetEventSlim();
        using var releaseMissing = new ManualResetEventSlim();
        var uiThread = Environment.CurrentManagedThreadId;
        var arm = 0;
        var missingReceipts = 0;
        var holdTimeouts = 0;
        var wrongThread = 0;
        var setup = new ProviderSetup(root)
        {
            OnProviderProbeDiagnostic = code =>
            {
                // The existing fixed-code diagnostic is emitted after the
                // missing executable observation and before Result returns.
                // No provider launch, secret, path or process output.
                if (code != "provider.probe.executable-missing") return;
                Interlocked.Increment(ref missingReceipts);
                if (Environment.CurrentManagedThreadId == uiThread) Interlocked.Increment(ref wrongThread);
                if (Interlocked.Exchange(ref arm, 0) == 0) return;
                observedMissing.Set();
                if (!releaseMissing.Wait(TimeSpan.FromSeconds(12))) Interlocked.Increment(ref holdTimeouts);
            }
        };
        var settings = new SettingsViewModel([local], [], setup, new ProviderSecrets(credentialDirectory), []);
        typeof(SettingsViewModel).GetProperty(nameof(SettingsViewModel.ScheduledTasks))!.SetValue(settings,
            new ScheduledTasksPageViewModel(() => throw new InvalidOperationException(), () => [], () => [], _ => [],
                _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException(), _ => false));
        settings.InitializeProviderDevices([new("metadata-only.invalid", "Metadata peer")]);
        settings.OpenPage("Providers");
        var probeFlag = typeof(SettingsViewModel).GetProperty("IsRefreshingProviderStatuses", hidden)!;
        var stop = typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!;
        var sync = typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!;
        var timestamp = typeof(SettingsViewModel).GetProperty("LocalProviderLastCheckedAt");
        var text = typeof(SettingsViewModel).GetProperty("LocalProviderLastCheckedText");
        var all = (List<SettingsProvider>)typeof(SettingsViewModel).GetField("_allProviders", hidden)!.GetValue(settings)!;
        var writes = 0;
        settings.ProviderConfigurationChanged += _ => ++writes;
        SettingsWindow? window = null;
        DateTimeOffset? Stamp() => timestamp?.GetValue(settings) is DateTimeOffset value ? value : null;
        bool Refreshing() => probeFlag.GetValue(settings) is true;
        bool Durable() => writes == 0 && observer.ReadSetting(key) == original &&
            !Directory.Exists(credentialDirectory) && !File.Exists(absent);
        void Mount()
        {
            window = new SettingsWindow { DataContext = settings, Width = 1320, Height = 890 };
            window.Show(); window.Activate(); Pump(120);
            Require(window.IsActive && settings.SelectedPage?.IsProviderSection == true,
                "actual Settings Providers page mounted");
        }
        TextBlock? Label()
        {
            // SettingsDetail is a DataTemplate with its own namescope. Use
            // its actual mounted descendant, not the window namescope.
            if (window is not { } mounted || mounted.FindControl<ContentControl>("SettingsDetail") is not { } detail)
                return null;
            return detail.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(label =>
                label.Name == "LocalProviderLastChecked" && ReferenceEquals(label.DataContext, settings) &&
                ReferenceEquals(TopLevel.GetTopLevel(label), mounted));
        }
        void DiagnoseFirst()
        {
            var label = Label();
            var mounted = window!;
            var current = typeof(SettingsViewModel).GetProperty("VisibleProviderListIsCurrent", hidden)?.GetValue(settings);
            var map = typeof(SettingsViewModel).GetField("_localProviderObservations", hidden)?.GetValue(settings) as System.Collections.IDictionary;
            var row = all.Single();
            var exact = settings.VisibleProviders.SequenceEqual(all, ReferenceEqualityComparer.Instance);
            var templateNames = mounted.GetVisualDescendants().OfType<TextBlock>().Count(item => item.Name == "LocalProviderLastChecked");
            Console.WriteLine($"Native local freshness diagnostic: stamp={Stamp() is not null}; map={map?.Count}; " +
                $"exactReceipt={map?.Contains(row)}; configMatches={row.Instance.Configuration == local.Configuration}; " +
                $"visibleListCurrent={current}; exactVisibleRows={exact}; windowName={mounted.FindControl<TextBlock>("LocalProviderLastChecked") is not null}; " +
                $"templateNames={templateNames}; exactLabel={label is not null}; labelVisible={label?.IsVisible}; " +
                $"effective={label?.IsEffectivelyVisible}; textNonempty={label?.Text?.Length > 0}; textMatches={Equals(label?.Text, text?.GetValue(settings))}.");
        }
        bool Hidden() => Label() is not { IsEffectivelyVisible: true };
        bool Visible() => Label() is { IsEffectivelyVisible: true, Text.Length: > 0 } label &&
            Equals(label.Text, text?.GetValue(settings));
        Button Button() => window!.GetVisualDescendants().OfType<Button>().Single(button =>
            ReferenceEquals(button.Command, settings.RefreshProviderStatusesManuallyCommand) &&
            button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        void ClickCheck()
        {
            var mounted = window ?? throw new InvalidOperationException("Settings window not mounted");
            var button = Button();
            button.BringIntoView(); Pump(40);
            var point = Center(button, mounted);
            Require(ReferenceEquals(window, mounted) && mounted.InputHitTest(point) is Avalonia.Visual hit &&
                (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)), "physical recheck owns actual hit");
            mounted.MouseMove(point); mounted.MouseDown(point, MouseButton.Left); mounted.MouseUp(point, MouseButton.Left);
        }
        void WaitFinished() => WaitFor(() => !Refreshing() && !settings.RefreshProviderStatusesManuallyCommand.IsRunning,
            "existing actual refresh has completed");
        void ArmMissing()
        {
            Require(!Refreshing() && !settings.RefreshProviderStatusesManuallyCommand.IsRunning,
                "only a settled owner may arm the exact missing diagnostic");
            observedMissing.Reset(); releaseMissing.Reset();
            Interlocked.Exchange(ref arm, 1);
        }
        void AwaitMissing(int exact)
        {
            WaitFor(() => observedMissing.IsSet, "actual absent executable result reached existing background diagnostic");
            Require(Refreshing() && settings.RefreshProviderStatusesManuallyCommand.IsRunning &&
                Volatile.Read(ref missingReceipts) == exact && Volatile.Read(ref wrongThread) == 0 &&
                Volatile.Read(ref holdTimeouts) == 0, "exact actual missing observation is held off the UI thread before acceptance");
        }
        void Install(params SettingsProvider[] rows)
        {
            // Metadata fixture replaces the accepted catalog through the
            // existing roster publication path; no private field mutation,
            // provider configuration command or remote check.
            sync.Invoke(settings, [rows]); Pump(60);
        }
        try
        {
            Mount();
            Require(all is [{ Health: null }] && settings.ProviderDeviceFilter?.Host == "" &&
                Stamp() is null && Hidden() && Durable() &&
                ProviderSetup.FindExecutable(local.Driver, absent) is null &&
                ProviderSetup.Validate(local.Driver, local.Configuration!, "") is null &&
                ProviderSetup.Validate(invalid.Driver, invalid.Configuration!, "") is not null &&
                ProviderSetup.Validate(remote.Driver, remote.Configuration!, "") is not null,
                "exact unobserved local absent executable and remote metadata-only fixture, no secret or durable mutation");
            Console.WriteLine("Native local provider freshness preflight: mounted actual unobserved local list, absent executable and isolated untouched config.");
            var pendingBeforeStamp = false;
            PropertyChangedEventHandler pending = (_, args) =>
            {
                if (args.PropertyName == "IsRefreshingProviderStatuses" && Refreshing())
                    pendingBeforeStamp |= Stamp() is null && Hidden() && all is [{ Health: null }];
            };
            settings.PropertyChanged += pending;
            var before = DateTimeOffset.UtcNow;
            ArmMissing();
            try
            {
                ClickCheck(); AwaitMissing(1);
                Require(Stamp() is null && Hidden() && all is [{ Health: null }] && Durable(),
                    "held actual Missing completion has not published a timestamp or new row");
            }
            finally { releaseMissing.Set(); settings.PropertyChanged -= pending; }
            WaitFinished();
            Require(pendingBeforeStamp && all is [{ Health: ProviderHealth.Missing }] && Durable() &&
                Volatile.Read(ref holdTimeouts) == 0 && Volatile.Read(ref wrongThread) == 0,
                "normal admitted physical refresh is pending before genuine local missing observation, with no process");
            DiagnoseFirst();
            if (!Visible()) Console.WriteLine("Native local provider freshness old outcome: genuine completed local Missing observation has no visible last-checked label.");
            Require(Visible() && Stamp() is { } first && first >= before && first <= DateTimeOffset.UtcNow,
                "real accepted local observation exposes the actual completion timestamp");
            var firstStamp = Stamp()!.Value;
            var firstLabel = Label()!.Text;
            var sameWhilePending = false;
            PropertyChangedEventHandler repeat = (_, args) =>
            {
                if (args.PropertyName == "IsRefreshingProviderStatuses" && Refreshing())
                    sameWhilePending |= Stamp() == firstStamp && Label()?.Text == firstLabel;
            };
            settings.PropertyChanged += repeat;
            ArmMissing();
            try
            {
                ClickCheck(); AwaitMissing(2);
                Require(Stamp() == firstStamp && Label()?.Text == firstLabel && Visible() && Durable(),
                    "actual repeated Missing result held before publication preserves the prior visible check time");
            }
            finally { releaseMissing.Set(); settings.PropertyChanged -= repeat; }
            WaitFinished();
            Require(sameWhilePending && Visible() && Stamp() >= firstStamp && Durable(),
                "repeat physical check retains prior actual timestamp until completion, never moves backwards");
            var secondStamp = Stamp()!.Value;
            window!.Close(); window = null; Mount();
            Require(Visible() && Stamp() == secondStamp && Durable(), "actual new Settings window keeps exact same local observation");
            var originalRow = all.Single();
            var switched = false;
            var refusedWhilePublishing = false;
            NotifyCollectionChangedEventHandler SwitchDuringReset = (_, args) =>
            {
                if (switched || args.Action != NotifyCollectionChangedAction.Reset) return;
                switched = true;
                refusedWhilePublishing = Stamp() is null;
                settings.ProviderDeviceFilter = settings.ProviderDevices.Single(item => item.Host.Length > 0);
            };
            settings.VisibleProviders.CollectionChanged += SwitchDuringReset;
            try { Install(originalRow, new SettingsProvider(remote, ProviderHealth.Misconfigured)); }
            finally { settings.VisibleProviders.CollectionChanged -= SwitchDuringReset; }
            Pump(80);
            Require(switched && refusedWhilePublishing && Hidden() && Stamp() is null &&
                settings.VisibleProviders.Single().Instance.InstanceId == remote.InstanceId && Durable(),
                "remote metadata-only route neither displays nor imports local freshness");
            settings.ProviderDeviceFilter = settings.ProviderDevices.Single(item => item.Host.Length == 0); Pump(80);
            Require(Visible() && Stamp() == secondStamp && Durable(), "return to exact local observation preserves its receipt");
            Install(new SettingsProvider(invalid));
            Require(Hidden() && Stamp() is null, "a replaced configuration retires the old observation");
            ClickCheck(); WaitFinished();
            Require(all is [{ Health: ProviderHealth.Misconfigured }] && Hidden() && Stamp() is null && Durable(),
                "existing invalid-configuration check returns before any executable and cannot stamp freshness");

            Install(new SettingsProvider(local));
            var publications = 0;
            void Published(IReadOnlyList<ProviderInstanceInfo> _) => ++publications;
            settings.ProvidersChanged += Published;
            ArmMissing();
            DateTimeOffset? accepted = null;
            try
            {
                ClickCheck(); AwaitMissing(3);
                Require(Hidden() && Stamp() is null && all is [{ Health: null }] && publications == 0 && Durable(),
                    "old exact Missing observation is held before publication");
                // Distinct existing background-list refresh supersedes the
                // manual one; its Missing result is not held.
                var newest = settings.RefreshProviderStatusesAsync();
                WaitFor(() => newest.IsCompletedSuccessfully && Volatile.Read(ref missingReceipts) == 4,
                    "newest genuine Missing result settles while retired old completion remains held");
                Require(publications == 1 && Visible() && Stamp() is not null &&
                    all is [{ Health: ProviderHealth.Missing }] && !releaseMissing.IsSet && Durable(),
                    "only newest accepted local result is visible while old worker remains held");
                accepted = Stamp();
            }
            catch
            {
                settings.ProvidersChanged -= Published;
                throw;
            }
            finally { releaseMissing.Set(); }
            try
            {
                WaitFinished();
                Require(publications == 1 && Visible() && Stamp() == accepted &&
                    all is [{ Health: ProviderHealth.Missing }] && Durable(),
                    "newest accepted local observation publishes, superseded request cannot create an independent receipt");
            }
            finally { settings.ProvidersChanged -= Published; }
            var newestStamp = Stamp()!.Value;
            Install();
            Require(Hidden() && Stamp() is null && settings.VisibleProviders.Count == 0 && Durable(),
                "empty catalog clears last checked rather than leaking old instance id receipt");
            Install(new SettingsProvider(local));
            Require(Hidden() && Stamp() is null && newestStamp >= secondStamp,
                "same id reintroduced is still unobserved, receipt is not cached by id");
            ArmMissing();
            var cancelled = false;
            try
            {
                ClickCheck(); AwaitMissing(5);
                Require(Hidden() && Stamp() is null && all is [{ Health: null }] && Durable(),
                    "genuine missing result is held before lifetime cancellation");
                cancelled = stop.Invoke(settings, null) is true;
            }
            finally { releaseMissing.Set(); }
            WaitFinished();
            Require(cancelled && all is [{ Health: null }] && Hidden() && Stamp() is null && Durable() &&
                Volatile.Read(ref missingReceipts) == 5 && Volatile.Read(ref holdTimeouts) == 0 &&
                Volatile.Read(ref wrongThread) == 0,
                "cancelled in-flight admission publishes no receipt or stale row");
            Console.WriteLine("Native local provider freshness accepted: physical local refresh, monotonic observation, actual remount, remote and invalid isolation, supersession, empty and cancellation.");
        }
        finally
        {
            releaseMissing.Set();
            stop.Invoke(settings, null);
            WaitFinished();
            window?.Close();
        }
    }
}
