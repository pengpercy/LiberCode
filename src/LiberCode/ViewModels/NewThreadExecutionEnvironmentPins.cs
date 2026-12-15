using System.Data.Common;
using LiberCode.Core.Projects;
using Microsoft.Data.Sqlite;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal const string ExecutionEnvironmentPinsSetting = "composer.executionEnvironmentPins.v1";
    private const int EnvironmentPinLimit = 128;
    private const int EnvironmentPinStorageLimit = 128 * 1024;

    private static string ExecutionEnvironmentPinKey(string host) =>
        host.Length == 0 ? "local" : $"ssh:{host}";

    private static string[] DecodeExecutionEnvironmentPins(string? raw) =>
        raw is { Length: <= EnvironmentPinStorageLimit }
            ? ProjectPickerOrder.Read(raw).Where(key => key == "local" ||
                (key.StartsWith("ssh:", StringComparison.Ordinal) && LiberCode.Providers.ProviderSetup.IsValidSshHost(key[4..])))
                .Take(EnvironmentPinLimit).ToArray()
            : [];

    internal IReadOnlyList<(NewThreadExecutionEnvironmentChoice Route, bool Pinned)> SnapshotExecutionEnvironmentChoices()
    {
        string[] pins;
        try { pins = DecodeExecutionEnvironmentPins(PersistentEngine?.ReadSetting(ExecutionEnvironmentPinsSetting)); }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException) { pins = []; }

        return NewThreadExecutionEnvironments
            .Select(route => (Route: route, Pinned: pins.Contains(ExecutionEnvironmentPinKey(route.Host), StringComparer.Ordinal)))
            .OrderByDescending(item => item.Pinned)
            .ThenByDescending(item => item.Route.Host.Length == 0)
            .ThenBy(item => Settings.ProviderDevices.FirstOrDefault(device => device.Host == item.Route.Host)?.Label ?? item.Route.Host,
                StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Route.Host, StringComparer.Ordinal)
            .ThenBy(item => item.Route.Project.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Route.Project.Id, StringComparer.Ordinal)
            .ToArray();
    }

    internal bool TrySetExecutionEnvironmentPin(NewThreadExecutionEnvironmentChoice route, bool desired, out bool busy)
    {
        busy = false;
        if (!IsNewThreadOpen || !CanChooseNewThreadExecutionEnvironment || PersistentEngine is not { } store ||
            !ExecutionRouteIsAvailable(route)) return false;

        var key = ExecutionEnvironmentPinKey(route.Host);
        try
        {
            return store.TryTransformSetting(ExecutionEnvironmentPinsSetting, raw =>
            {
                if (raw is { Length: > EnvironmentPinStorageLimit }) return null;
                var current = DecodeExecutionEnvironmentPins(raw);
                if (current.Contains(key, StringComparer.Ordinal) == desired)
                    return raw ?? ProjectPickerOrder.Write(current);
                if (desired && current.Length >= EnvironmentPinLimit) return null;
                var next = desired ? current.Append(key).ToArray() : current.Where(existing => existing != key).ToArray();
                var encoded = ProjectPickerOrder.Write(next);
                return encoded.Length <= EnvironmentPinStorageLimit ? encoded : null;
            }, timeoutSeconds: 1);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
        {
            busy = true;
            return false;
        }
        catch (Exception ex) when (ex is DbException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
