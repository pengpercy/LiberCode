using System.Diagnostics;
using LiberCode.Core.Updates;

namespace LiberCode.Providers;

internal static class CodexAppServerStartup
{
    internal const string ClientName = "libercode";
    internal const string OriginatorOverride = "CODEX_INTERNAL_ORIGINATOR_OVERRIDE";

    internal static string InitializeParams { get; } =
        "{\"clientInfo\":{\"name\":" + ProviderWire.Quote(ClientName) +
        ",\"title\":\"LiberCode\",\"version\":" +
        ProviderWire.Quote(AppVersionProvider.GetCurrentVersion().ToString()) +
        "},\"capabilities\":{\"experimentalApi\":true}}";

    internal static void ApplyLocalOriginator(ProcessStartInfo start)
    {
        // Codex may fetch and cache its catalog before the initialize frame is sent.
        // Set our own originator at spawn without overriding an explicit environment.
        if (!start.Environment.ContainsKey(OriginatorOverride))
            start.Environment[OriginatorOverride] = ClientName;
    }

    internal static ProviderLaunch ForStartupProbe(ProviderLaunch launch, IReadOnlyList<string> arguments) =>
        launch with { Arguments = FilterProbeArguments(arguments) };

    private static IReadOnlyList<string> FilterProbeArguments(IReadOnlyList<string> arguments)
    {
        var filtered = new List<string>();
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (argument == "--") break;
            if (argument is "--strict-config" or "--oss")
            {
                filtered.Add(argument);
                continue;
            }

            var equals = argument.IndexOf('=');
            var attachedShortValue = argument.Length > 2 && argument[0] == '-' &&
                argument[1] is 'c' or 'p' && argument[2] != '=';
            var flag = attachedShortValue ? argument[..2] : equals > 0 ? argument[..equals] : argument;
            if (flag is not ("-c" or "--config" or "-p" or "--profile" or "--enable" or "--disable" or "--local-provider"))
                continue;

            var suffix = attachedShortValue ? argument[2..] : equals > 0 ? argument[(equals + 1)..] : null;
            if (suffix is null && i + 1 < arguments.Count && !arguments[i + 1].StartsWith('-'))
            {
                var value = arguments[++i];
                if (!AllowsProbeArgument(flag, value)) continue;
                filtered.Add(argument);
                filtered.Add(value);
            }
            else if (suffix is not null && AllowsProbeArgument(flag, suffix))
            {
                filtered.Add(argument);
            }
        }
        return filtered;
    }

    private static bool AllowsProbeArgument(string flag, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (flag is not ("-c" or "--config")) return true;
        var equals = value.IndexOf('=');
        if (equals <= 0) return false;
        var key = value[..equals].Trim().Trim('\'', '"').Trim();
        // Account/catalog lookup must not include overrides reserved for live turns.
        return key is not ("sandbox_mode" or "approval_policy" or "approvals_reviewer");
    }
}
