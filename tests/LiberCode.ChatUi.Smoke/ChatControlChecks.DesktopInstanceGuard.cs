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
        if (OperatingSystem.IsLinux()) VerifyDesktopFileActivation(guard);
    }

    private static void VerifyDesktopFileActivation(Type guard)
    {
        if (!OperatingSystem.IsLinux()) return;
        var activation = typeof(MainWindowViewModel).Assembly.GetType("LiberCode.Helpers.DesktopInstanceActivation") ??
            throw new InvalidOperationException("The existing desktop can receive a second-launch signal through its private instance directory.");
        var profile = Directory.CreateTempSubdirectory("libercode-desktop-file-activation-");
        try
        {
            const BindingFlags hidden = BindingFlags.Static | BindingFlags.NonPublic;
            using var keeper = (IDisposable)guard.GetMethod("AcquireUnix", hidden)!.Invoke(null, [profile.FullName])!;
            Require((bool)guard.GetProperty("IsPrimaryInstance")!.GetValue(keeper)!,
                "the fixture holds the real desktop instance lock for its private scope");
            var request = activation.GetMethod("Request")!;
            var attach = activation.GetMethod("Attach")!;
            bool Activate(string? appData = null) => (bool)request.Invoke(null, [appData ?? profile.FullName])!;
            using var revealed = new SemaphoreSlim(0);

            // The secondary can arrive just after the lock is acquired but
            // before the primary has initialized its listener.
            var startedUtc = DateTime.UtcNow;
            Require(Activate() && Activate(), "startup signals share a single accepted file pulse");
            var scope = Path.Combine(profile.FullName, "LiberCode", "desktop-activation");
            var marker = Path.Combine(scope, "show.pending");
            Require(Directory.EnumerateFileSystemEntries(scope).SequenceEqual([marker]) &&
                new FileInfo(marker).Length == 0, "the channel contains one empty pulse and no payload");
            using var primary = (IDisposable)Activator.CreateInstance(activation, [profile.FullName, startedUtc])!;
            Require(!revealed.Wait(TimeSpan.FromMilliseconds(220)), "startup cannot activate an unattached window");
            attach.Invoke(primary, [(Action)(() => revealed.Release())]);
            Require(revealed.Wait(TimeSpan.FromSeconds(3)), "a startup pulse is delivered when the existing window attaches");
            Require(!revealed.Wait(TimeSpan.FromMilliseconds(280)), "coalesced startup pulses reveal the window once");

            Require(Activate(), "a subsequent launch can notify the same primary");
            Require(revealed.Wait(TimeSpan.FromSeconds(3)), "the same window receives a later independent pulse");
            Require(!File.Exists(marker), "a handled activation never remains in the instance directory");

            var future = Path.Combine(scope, "fixture-future.pending");
            using (new FileStream(future, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            })) { }
            File.SetLastWriteTimeUtc(future, DateTime.UtcNow.AddHours(1));
            // Publish only after setting its time, so the live poller never sees a valid transient state.
            File.Move(future, marker);
            Require(SpinWait.SpinUntil(() => !File.Exists(marker), TimeSpan.FromSeconds(3)) &&
                !revealed.Wait(TimeSpan.FromMilliseconds(320)),
                "a real future-dated empty marker is discarded without raising the window");

            var untouched = Path.Combine(profile.FullName, "untouched.txt");
            File.WriteAllText(untouched, "literal untouched payload");
            File.CreateSymbolicLink(marker, untouched);
            Require(!Activate() && !revealed.Wait(TimeSpan.FromMilliseconds(300)) &&
                new FileInfo(marker).LinkTarget == untouched && File.ReadAllText(untouched) == "literal untouched payload",
                "neither process uses or removes a link at the activation marker");
            File.Delete(marker);

            var privateMode = File.GetUnixFileMode(scope);
            File.SetUnixFileMode(scope, privateMode | UnixFileMode.GroupWrite);
            try
            {
                Require(!Activate() && !File.Exists(marker), "a group-writable activation directory is rejected");
            }
            finally { File.SetUnixFileMode(scope, privateMode); }
            var linkedProfile = Path.Combine(profile.FullName, "linked");
            Directory.CreateSymbolicLink(linkedProfile, profile.FullName);
            Require(!Activate(linkedProfile) && !File.Exists(marker), "activation rejects a linked profile ancestor");

            primary.Dispose();
            Require(Activate() && !revealed.Wait(TimeSpan.FromMilliseconds(300)),
                "a late request cannot run the callback after the primary listener closes");
        }
        finally { profile.Delete(recursive: true); }
        Console.WriteLine("Desktop activation: private real file pulse, early coalescing, subsequent reveal and safe close.");
    }
}
