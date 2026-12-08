using System.Reflection;
using System.Text;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void DesktopInstanceGuard()
    {
        const BindingFlags hidden = BindingFlags.Static | BindingFlags.NonPublic;
        var guard = typeof(MainWindowViewModel).Assembly.GetType("LiberCode.Helpers.SingleInstanceGuard")!;
        var windowsName = guard.GetField("WindowsMutexName", hidden)!.GetRawConstantValue() as string;
        Require(windowsName == @"Local\LiberCode.SingleInstance",
            "Windows startup uses its established session-local mutex name, not a named pipe");

        if (OperatingSystem.IsWindows()) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-single-instance-");
        try
        {
            var longName = string.Concat(Enumerable.Repeat("测试", 30));
            var first = fixture.CreateSubdirectory(longName).CreateSubdirectory(longName).FullName;
            var second = fixture.CreateSubdirectory("other-app-data").FullName;
            var lockPath = Path.Combine(first, "LiberCode", "instance.lock");
            Require(Encoding.UTF8.GetByteCount(lockPath) > 107, "fixture exceeds Unix socket budgets without overlong file names");
            var acquire = guard.GetMethod("AcquireUnix", hidden)!;
            var primary = guard.GetProperty("IsPrimaryInstance")!;
            IDisposable Open(string root) => (IDisposable)acquire.Invoke(null, [root])!;
            bool Owns(IDisposable lease) => (bool)primary.GetValue(lease)!;
            using (var keeper = Open(first))
            {
                Require(Owns(keeper) && File.Exists(lockPath), "a long UTF-8 app-data root hosts only the real regular-file lock");
                using var duplicate = Open(first);
                Require(!Owns(duplicate), "another instance cannot acquire the same app-data lock");
                using var neighbor = Open(second);
                Require(Owns(neighbor) && File.Exists(Path.Combine(second, "LiberCode", "instance.lock")),
                    "different private test scopes have independent lock files");
            }
            using var reacquired = Open(first);
            Require(Owns(reacquired), "closing the primary releases the chosen scope without removing the lock file");
        }
        finally { fixture.Delete(recursive: true); }
        Console.WriteLine("Desktop instance guard: Unix scoped file lock contention, UTF-8 long path, release; Windows name only.");
    }
}
