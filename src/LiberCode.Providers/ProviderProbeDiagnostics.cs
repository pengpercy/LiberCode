namespace LiberCode.Providers;

internal sealed class ProviderStartupOutputLimitException(string message) : IOException(message) { }

internal static class ProviderProbeDiagnostics
{
    internal const string ExecutableMissing = "provider.probe.executable-missing";
    internal const string Timeout = "provider.probe.timeout";
    internal const string OutputLimit = "provider.probe.output-limit";

    // A broken diagnostics sink must not affect discovery. No command, path,
    // argument, exception message, stdout, or stderr crosses this boundary.
    internal static void Report(Action<string>? write, string eventCode)
    {
        try { write?.Invoke(eventCode); }
        catch (Exception) { }
    }
}
