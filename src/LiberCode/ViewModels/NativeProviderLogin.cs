using System.Diagnostics;
using System.Text;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

internal static class NativeProviderLogin
{
    public static void Open(ProviderLaunch launch)
    {
        // The vendor CLI owns credential prompts and browser callbacks. The terminal command
        // receives profile paths and launch arguments, never the instance's stored secret.
        ProcessStartInfo start;
        if (OperatingSystem.IsWindows())
        {
            static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
            var environment = launch.RemovedEnvironment.Select(key =>
                    $"Remove-Item -LiteralPath {Quote("Env:" + key)} -ErrorAction SilentlyContinue")
                .Concat(launch.Environment.Select(entry => $"$env:{entry.Key} = {Quote(entry.Value)}"));
            var command = string.Join("\n", environment.Append("& " + string.Join(" ", launch.Arguments.Prepend(launch.Executable).Select(Quote))));
            start = new ProcessStartInfo("powershell.exe") { UseShellExecute = true };
            start.ArgumentList.Add("-NoExit");
            start.ArgumentList.Add("-EncodedCommand");
            start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        }
        else
        {
            static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";
            var command = "exec env " + string.Join(" ", launch.RemovedEnvironment.SelectMany(key => new[] { "-u", key })
                .Concat(launch.Environment.Select(entry => $"{entry.Key}={entry.Value}"))
                .Append(launch.Executable).Concat(launch.Arguments).Select(Quote));
            if (OperatingSystem.IsMacOS())
            {
                var path = Path.Combine(Path.GetTempPath(), $"libercode-login-{Guid.NewGuid():N}.command");
                using (var writer = new StreamWriter(new FileStream(path, new FileStreamOptions
                {
                    Access = FileAccess.Write, Mode = FileMode.CreateNew,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                })))
                {
                    writer.WriteLine("#!/bin/sh");
                    writer.WriteLine("rm -f -- \"$0\"");
                    writer.WriteLine(command);
                }
                start = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
                foreach (var arg in new[] { "-a", "Terminal", path }) start.ArgumentList.Add(arg);
            }
            else
            {
                start = new ProcessStartInfo("x-terminal-emulator") { UseShellExecute = false };
                foreach (var arg in new[] { "-e", "/bin/sh", "-c", command }) start.ArgumentList.Add(arg);
            }
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot open login terminal.");
    }
}
