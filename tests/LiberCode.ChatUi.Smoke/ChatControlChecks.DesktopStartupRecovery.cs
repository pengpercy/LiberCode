using System.Reflection;
using Avalonia.Controls;
using LiberCode.Core.Persistence;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void DesktopStartupRecovery()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-startup-recovery-");
        var path = Path.Combine(temp.FullName, "workspace.sqlite");
        const string key = "fixture.keep-existing";
        const string value = "existing workspace data";
        using (var original = new SqliteOrchestrationEngine(path))
            original.WriteSetting(key, value);

        Window? main = null;
        Window? recovery = null;
        IDisposable? coordinator = null;
        var attempts = 0;
        var recovered = 0;
        var closeCalls = 0;
        int? exit = null;
        var knownFailures = new List<int>();
        try
        {
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var type = typeof(MainWindow).Assembly.GetType("LiberCode.Helpers.DesktopStartupRecovery");
            Require(type is not null, "native desktop has a real pre-readiness recovery flow rather than exiting on a local SQLite startup failure");

            var builder = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite,
                Pooling = false, DefaultTimeout = 1 };
            using var owner = new SqliteConnection(builder.ConnectionString);
            owner.Open();
            using var held = owner.BeginTransaction(deferred: false);
            using (var command = owner.CreateCommand())
            {
                command.Transaction = held;
                command.CommandText = "UPDATE app_settings SET value = value WHERE key = $key;";
                command.Parameters.AddWithValue("$key", key);
                Require(command.ExecuteNonQuery() == 1, "the original workspace data exists under the real SQLite reservation");
            }

            Func<CancellationToken, Task<Window>> tryStart = async token =>
            {
                attempts++;
                // The ordinary initialized desktop has a read-only fast
                // path. Exercise the real write reservation needed to
                // initialize an incomplete startup before reading the seed.
                await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    using var probe = new SqliteConnection(builder.ConnectionString);
                    probe.Open();
                    try
                    {
                        using var reservation = probe.BeginTransaction(deferred: false);
                        reservation.Rollback();
                    }
                    catch (SqliteException sqlite) { knownFailures.Add(sqlite.SqliteErrorCode); throw; }
                    using var restored = new SqliteOrchestrationEngine(path);
                    Require(restored.ReadSetting(key) == value, "the successful retry opens original workspace data without resetting it");
                }, token);
                return new MainWindow { Width = 900, Height = 620 };
            };
            Action<Window> presentMain = window => { recovered++; main = window; };
            Action<int> quit = code => exit = code;
            coordinator = (IDisposable)Activator.CreateInstance(type!, flags, null, [tryStart, presentMain, quit], null)!;
            var start = type!.GetMethod("Start", flags)!;
            var recoveryProperty = type.GetProperty("RecoveryWindow", flags)!;
            start.Invoke(coordinator, []);
            Wait(() => (recovery = recoveryProperty.GetValue(coordinator) as Window) is { IsVisible: true },
                "a real native recovery window opens for a pre-ready locked workspace");
            var shown = recovery!;
            shown.Closed += (_, _) => closeCalls++;
            var reason = shown.FindControl<TextBlock>("StartupRecoveryReason")!;
            var details = reason.Text ?? "";
            Require(knownFailures.Count == 1 && knownFailures[0] is 5 or 6 && attempts == 1 && main is null && exit is null,
                "pre-ready failure originated from a real SQLite busy/locked result with no normal window or process exit");
            Require((details.Contains("busy", StringComparison.OrdinalIgnoreCase) ||
                     details.Contains("locked", StringComparison.OrdinalIgnoreCase) ||
                     details.Contains("锁", StringComparison.Ordinal) || details.Contains("占用", StringComparison.Ordinal)) &&
                    !details.Contains(temp.FullName, StringComparison.Ordinal),
                "the visible recovery window explains the storage lock without leaking the private fixture path");

            held.Rollback();
            var retry = shown.FindControl<Button>("RetryStartupRecovery")!;
            Require(retry.IsEffectivelyVisible && retry.IsEffectivelyEnabled, "the busy recovery offers an actual enabled Retry button");
            Click(shown, retry);
            Wait(() => main is not null, "clicking Retry reopens the original local database and creates the normal native window");
            Require(attempts == 2 && recovered == 1 && !main!.IsVisible && shown.IsVisible && closeCalls == 0,
                "a successful open is not enough to dismiss recovery before the normal window is visible");
            main!.Show();
            Wait(() => !shown.IsVisible && closeCalls == 1, "the now-visible native main window closes recovery exactly once");
            start.Invoke(coordinator, []);
            Pump(150);
            Require(attempts == 2 && recovered == 1 && closeCalls == 1 && exit is null && main?.IsVisible == true,
                "duplicate startup notification after readiness cannot reopen recovery or restart the workspace");

            using var verify = new SqliteOrchestrationEngine(path);
            Require(verify.ReadSetting(key) == value, "recovering the startup retains the original database contents");
        }
        finally
        {
            coordinator?.Dispose();
            if (main?.IsVisible == true) main.Close();
            if (recovery?.IsVisible == true) recovery.Close();
            SqliteConnection.ClearAllPools();
            temp.Delete(recursive: true);
        }

        static void Wait(Func<bool> condition, string description)
        {
            for (var tick = 0; tick < 200 && !condition(); tick++) Pump(25);
            Require(condition(), description);
        }
    }
    internal static void DesktopStartupIncompatible()
    {
        var temp = Directory.CreateTempSubdirectory("libercode-future-startup-");
        var path = Path.Combine(temp.FullName, "future-workspace.sqlite");
        var setup = new SqliteConnectionStringBuilder
        {
            DataSource = path, Pooling = false, Mode = SqliteOpenMode.ReadWrite, DefaultTimeout = 1
        };
        IDisposable? coordinator = null;
        Window? recovery = null;
        try
        {
            using (var original = new SqliteOrchestrationEngine(path))
                original.WriteSetting("fixture.future-data", "do not modify");
            using (var db = new SqliteConnection(setup.ConnectionString))
            {
                db.Open();
                using var command = db.CreateCommand();
                command.CommandText = """
                    CREATE TABLE future_version_only(value TEXT NOT NULL);
                    INSERT INTO future_version_only VALUES ('newer app data');
                    PRAGMA user_version = 125;
                    """;
                command.ExecuteNonQuery();
            }
            var before = ReadSnapshot();

            const BindingFlags instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            const BindingFlags staticMethod = BindingFlags.NonPublic | BindingFlags.Static;
            var assembly = typeof(MainWindow).Assembly;
            var recoveryType = assembly.GetType("LiberCode.Helpers.DesktopStartupRecovery");
            Require(recoveryType is not null, "expected future database failures use the native startup recovery window");
            var open = assembly.GetType("LiberCode.App")!.GetMethod("OpenStartupWorkspace", staticMethod);
            Require(open is not null, "the fixture exercises the actual desktop storage compatibility classifier");
            var attempts = 0;
            int? exit = null;
            Func<CancellationToken, Task<Window>> tryStart = _ =>
            {
                attempts++;
                try
                {
                    using var unexpected = (IDisposable?)open!.Invoke(null, [path]);
                    throw new InvalidOperationException("A future workspace must not open.");
                }
                catch (TargetInvocationException failure) when (failure.InnerException is { } cause)
                {
                    return Task.FromException<Window>(cause);
                }
            };
            Action<Window> show = _ => throw new InvalidOperationException("A future workspace must not enter the main window.");
            Action<int> quit = code => exit = code;
            coordinator = (IDisposable)Activator.CreateInstance(recoveryType!, instance, null, [tryStart, show, quit], null)!;
            recoveryType!.GetMethod("Start", instance)!.Invoke(coordinator, []);
            var recoveryWindow = recoveryType.GetProperty("RecoveryWindow", instance)!;
            Wait(() => (recovery = recoveryWindow.GetValue(coordinator) as Window) is { IsVisible: true },
                "the actual future schema gets a visible recovery window without opening the workspace");
            var shown = recovery!;
            var reason = shown.FindControl<TextBlock>("StartupRecoveryReason")!.Text ?? "";
            var retry = shown.FindControl<Button>("RetryStartupRecovery")!;
            var close = shown.FindControl<Button>("ExitStartupRecovery")!;
            Require(!retry.IsEffectivelyVisible && close.IsEffectivelyVisible && close.IsEffectivelyEnabled &&
                (reason.Contains("compatible", StringComparison.OrdinalIgnoreCase) || reason.Contains("兼容", StringComparison.Ordinal)) &&
                !reason.Contains(temp.FullName, StringComparison.Ordinal),
                "incompatible schema shows sanitized compatibility guidance and an Exit action, never Retry");
            Require(ReadSnapshot() == before, "merely reaching the recovery screen cannot downgrade or rewrite the original database");
            Click(shown, close);
            Wait(() => exit is not null, "the real Exit button offers a non-hanging failure path");
            Require(exit == 1 && attempts == 1 && ReadSnapshot() == before,
                "exiting after incompatible storage preserves schema receipt, existing workspace data and future-only rows");
        }
        finally
        {
            coordinator?.Dispose();
            if (recovery?.IsVisible == true) recovery.Close();
            SqliteConnection.ClearAllPools();
            temp.Delete(recursive: true);
        }

        (long Version, string Workspace, string Future, long SchemaObjects) ReadSnapshot()
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder(setup.ConnectionString)
                { Mode = SqliteOpenMode.ReadOnly }.ConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version;";
            var version = (long)command.ExecuteScalar()!;
            command.CommandText = "SELECT value FROM app_settings WHERE key = 'fixture.future-data';";
            var workspace = (string)command.ExecuteScalar()!;
            command.CommandText = "SELECT value FROM future_version_only;";
            var future = (string)command.ExecuteScalar()!;
            command.CommandText = "SELECT count(*) FROM sqlite_schema;";
            return (version, workspace, future, (long)command.ExecuteScalar()!);
        }

        static void Wait(Func<bool> condition, string description)
        {
            for (var tick = 0; tick < 150 && !condition(); tick++) Pump(25);
            Require(condition(), description);
        }
    }

}
