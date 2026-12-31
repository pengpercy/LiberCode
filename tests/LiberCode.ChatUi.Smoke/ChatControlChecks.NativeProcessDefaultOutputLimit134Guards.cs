using System.Diagnostics;
using System.Text;
using LiberCode.Core.Projects;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal const string DefaultOutputLimit134GuardProbeSwitch = "--native-process-default-output-limit-134-guard-probe";

    internal static async Task<int> NativeProcessDefaultOutputLimit134GuardProbe(string variant)
    {
        byte[]? payload = variant switch
        {
            "multi-read-131072" => Encoding.UTF8.GetBytes(new string('q', 131072)),
            "utf32-le-128" => [0xff, 0xfe, 0x00, 0x00, .. new UTF32Encoding(false, false).GetBytes(new string('x', 31))],
            "utf32-be-128" => [0x00, 0x00, 0xfe, 0xff, .. new UTF32Encoding(true, false).GetBytes(new string('x', 31))],
            _ => null,
        };
        if (payload is null) return 4;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var output = Console.OpenStandardOutput();
        await output.WriteAsync(payload.AsMemory(), deadline.Token).ConfigureAwait(false);
        await output.FlushAsync(deadline.Token).ConfigureAwait(false);
        return 0;
    }

    internal static void NativeProcessDefaultOutputLimit134Guards()
    {
        var host = Environment.ProcessPath ?? throw new InvalidOperationException("Missing smoke process path.");
        var assembly = typeof(ChatControlChecks).Assembly.Location;
        Require(Path.IsPathFullyQualified(host) && File.Exists(host) &&
            Path.IsPathFullyQualified(assembly) && File.Exists(assembly),
            "the exact running smoke host and assembly exist for finite guard controls");

        (int ExitCode, string StdOut, string StdErr) Run(string variant, int maximum)
        {
            var start = new ProcessStartInfo(host) { WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false };
            if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(assembly);
            start.ArgumentList.Add(DefaultOutputLimit134GuardProbeSwitch);
            start.ArgumentList.Add(variant);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            return Task.Run(() => ProjectMachine.RunProcessAsync(start, null, deadline.Token,
                maximumOutputBytes: maximum), deadline.Token).GetAwaiter().GetResult();
        }

        void Exact(string variant)
        {
            var result = Run(variant, 128);
            Require(result.ExitCode == 0 && result.StdErr == "" && result.StdOut == new string('x', 31),
                $"fixed finite guard {variant} preserves default UTF-32 BOM decoding at exact raw byte cap");
        }

        void Reject(string variant, int limit, int observed)
        {
            bool rejected = false;
            try { _ = Run(variant, limit); }
            catch (InvalidDataException error)
            {
                rejected = error.Message == FormattableString.Invariant(
                    $"Process stdout produced {observed} bytes, exceeding the {limit} byte limit");
            }
            Require(rejected, $"fixed finite guard {variant} reports exact total observed bytes without partial output or payload disclosure");
        }

        Exact("utf32-le-128");
        Exact("utf32-be-128");
        Reject("utf32-le-128", 127, 128);
        Reject("utf32-be-128", 127, 128);
        Console.WriteLine("Native default output limit 134 guards preflight: UTF32 LE/BE exact 128 raw bytes decode 31 characters, both reject at cap127 without payload.");
        Reject("multi-read-131072", 128, 131072);
        Console.WriteLine("Native default output limit 134 guards accepted: finite 131072-byte stdout drains across multiple reads and reports exact total at cap128 without payload or partial output.");
    }
}
