using System.Diagnostics;
using System.Text;
using LiberCode.Core.Projects;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal const string DefaultOutputLimit134ProbeSwitch = "--native-process-default-output-limit-134-probe";

    internal static async Task<int> NativeProcessDefaultOutputLimit134Probe(string variant)
    {
        byte[]? payload = variant switch
        {
            "ascii-2048" => Encoding.UTF8.GetBytes(new string('x', 2048)),
            "ascii-128" => Encoding.UTF8.GetBytes(new string('x', 128)),
            "ascii-127" => Encoding.UTF8.GetBytes(new string('x', 127)),
            "utf8-128" => Encoding.UTF8.GetBytes(new string('é', 64)),
            "utf8-bom-128" => [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(new string('x', 125))],
            "utf16-bom-128" => [0xff, 0xfe, .. Encoding.Unicode.GetBytes(new string('x', 63))],
            "utf8-invalid-128" => [0xff, .. Encoding.UTF8.GetBytes(new string('x', 127))],
            _ => null,
        };
        if (payload is null) return 4;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var output = Console.OpenStandardOutput();
        await output.WriteAsync(payload.AsMemory(), deadline.Token).ConfigureAwait(false);
        await output.FlushAsync(deadline.Token).ConfigureAwait(false);
        return 0;
    }

    internal static void NativeProcessDefaultOutputLimit134()
    {
        var host = Environment.ProcessPath ?? throw new InvalidOperationException("Missing smoke process path.");
        var assembly = typeof(ChatControlChecks).Assembly.Location;
        Require(Path.IsPathFullyQualified(host) && File.Exists(host) &&
            Path.IsPathFullyQualified(assembly) && File.Exists(assembly),
            "the exact running smoke host and assembly exist");

        (int ExitCode, string StdOut, string StdErr) Run(string variant, int? maximum, Encoding? encoding = null)
        {
            var start = new ProcessStartInfo(host) { WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false };
            if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(assembly);
            start.ArgumentList.Add(DefaultOutputLimit134ProbeSwitch);
            start.ArgumentList.Add(variant);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            return Task.Run(() => ProjectMachine.RunProcessAsync(start, null, deadline.Token,
                stdoutEncoding: encoding, maximumOutputBytes: maximum), deadline.Token).GetAwaiter().GetResult();
        }

        void Exact(string variant, int? maximum, string expected, Encoding? encoding = null)
        {
            var result = Run(variant, maximum, encoding);
            Require(result.ExitCode == 0 && result.StdErr == "" && result.StdOut == expected,
                $"fixed finite process {variant} has exact successful stdout and empty stderr");
        }

        Exact("ascii-127", 128, new string('x', 127));
        Exact("ascii-128", 128, new string('x', 128));
        Exact("utf8-128", 128, new string('é', 64));
        Exact("utf8-bom-128", 128, new string('x', 125));
        Exact("utf16-bom-128", 128, new string('x', 63));
        Exact("utf8-invalid-128", 128, "\ufffd" + new string('x', 127));
        Exact("ascii-2048", null, new string('x', 2048));
        Exact("utf8-bom-128", 128, "\ufeff" + new string('x', 125), Encoding.UTF8);
        bool explicitOverflow = false;
        try { _ = Run("ascii-2048", 128, Encoding.UTF8); }
        catch (InvalidDataException) { explicitOverflow = true; }
        Require(explicitOverflow, "existing explicit encoding limit still rejects overflowing output");
        Console.WriteLine("Native default output limit 134 preflight: fixed same-host finite children, exact byte boundary, UTF8 multibyte/BOM/fallback and explicit encoding/unlimited controls passed.");

        bool rejected = false;
        try
        {
            var result = Run("ascii-2048", 128);
            if (result.ExitCode == 0 && result.StdErr == "" && result.StdOut == new string('x', 2048))
                Console.WriteLine("Native default output limit 134 actual omission: explicit 128 byte cap with default encoding returns all 2048 stdout bytes.");
        }
        catch (InvalidDataException error)
        {
            rejected = error.Message == "Process stdout produced 2048 bytes, exceeding the 128 byte limit";
        }
        Require(rejected, "the default encoding path respects explicit stdout byte cap and reports exact observed/max counts without partial output");
        Console.WriteLine("Native default output limit 134 accepted: finite actual 2048-byte stdout rejected at explicit 128-byte cap with exact nonsensitive count message and preserved default decoding controls.");
    }
}
