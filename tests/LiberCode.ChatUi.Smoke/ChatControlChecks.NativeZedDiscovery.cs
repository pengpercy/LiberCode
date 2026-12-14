using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeZedDiscovery()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("lc-zed-discovery-");
        var home = root.CreateSubdirectory("user").FullName;
        var bin = root.CreateSubdirectory("system bin").FullName;
        var executable = Path.Combine(bin, "zed");
        var log = Path.Combine(root.FullName, "probes");
        var env = new Dictionary<string, string> { ["HOME"] = home, ["PATH"] = bin, ["LC_ZED_PROBES"] = log };
        var previous = env.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
        var details = new ThreadDetails { DataContext = vm };
        var window = new Window { Width = 680, Height = 640, Content = details };
        try
        {
            foreach (var (name, value) in env) Environment.SetEnvironmentVariable(name, value);
            WriteProbe(executable, "A");
            window.Show();
            var chooser = details.FindControl<Button>("EditorDropdownButton")!;
            var flyout = (Flyout)chooser.Flyout!;
            var option = ((StackPanel)flyout.Content!).Children.OfType<Button>().Single(button => Equals(button.Content, "Zed"));
            var reports = 0;
            var cleared = 0;
            vm.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName != nameof(vm.CanChooseLinuxZed)) return;
                if (vm.CanChooseLinuxZed) reports++;
                else cleared++;
            };

            Open();
            Require(File.ReadAllLines(log).SequenceEqual(["A"]), "the first editor visit really ran one Zed version probe");
            var before = cleared;
            Open();
            Require(File.ReadAllLines(log).SequenceEqual(["A"]),
                "reopening the editor picker must reuse the confirmed Zed without another version probe");
            Require(cleared == before, "the valid choice did not temporarily disappear on the warm visit");

            var timestamp = File.GetLastWriteTimeUtc(executable);
            var length = new FileInfo(executable).Length;
            WriteProbe(executable + ".new", "B");
            File.SetLastWriteTimeUtc(executable + ".new", timestamp);
            File.Move(executable + ".new", executable, overwrite: true);
            Require(new FileInfo(executable).Length == length && File.GetLastWriteTimeUtc(executable) == timestamp,
                "replacement preserves path, length and modification time");
            Open();
            Require(File.ReadAllLines(log).SequenceEqual(["A", "B"]), "another inode at the same path requires a new probe");

            var preferred = Path.Combine(Directory.CreateDirectory(Path.Combine(home, ".local", "bin")).FullName, "zed");
            WriteProbe(preferred, "C");
            Open();
            Require(File.ReadAllLines(log).SequenceEqual(["A", "B", "C"]), "a newly installed user editor outranks the cached system editor");
            File.Delete(preferred);
            Open();
            Require(File.ReadAllLines(log).SequenceEqual(["A", "B", "C", "B"]), "only the last successful editor is retained");

            // An explicit open must still probe the selected path again, not trust the warm listing.
            flyout.Hide();
            vm.DetailsEditor = "Zed";
            WriteProbe(executable + ".bad", "D", valid: false);
            File.Move(executable + ".bad", executable, overwrite: true);
            vm.OpenPathInConfiguredEditor(home);
            Wait(() => !vm.CanChooseLinuxZed, "a failed pre-launch check withdraws the old offer");
            Require(File.ReadAllLines(log).SequenceEqual(["A", "B", "C", "B", "D"]),
                "the replaced editor received only a fresh version check, never the requested path");

            void Open()
            {
                if (flyout.IsOpen) { flyout.Hide(); Pump(80); }
                Wait(() => !flyout.IsOpen && chooser.IsEffectivelyVisible && chooser.Bounds.Width > 0 &&
                    (window.InputHitTest(Center(chooser, window)) as Visual)?.FindAncestorOfType<Button>(includeSelf: true) == chooser,
                    "the real editor dropdown is the pointer target");
                var prior = reports;
                Click(window, chooser);
                // Old visibility alone would let a pending second scan pass this test.
                Wait(() => reports > prior && flyout.IsOpen && option.IsEffectivelyVisible && option.IsEnabled &&
                    option.Bounds.Width > 0, "the current editor lookup completed and offered Zed");
            }
        }
        finally
        {
            window.Close();
            foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
            root.Delete(recursive: true);
        }

        static void WriteProbe(string file, string tag, bool valid = true)
        {
            if (!OperatingSystem.IsLinux()) return;
            File.WriteAllText(file, $$"""
                #!/bin/sh
                if [ "$#" != 1 ] || [ "$1" != "--version" ]; then
                    printf 'unexpected\n' >> "$LC_ZED_PROBES"
                    exit 1
                fi
                printf '%s\n' '{{tag}}' >> "$LC_ZED_PROBES"
                printf '%s\n' '{{(valid ? "Zed 0.200.0" : "OpenZFS zed")}}'
                """ + "\n");
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        static void Wait(Func<bool> ready, string message)
        {
            var watch = Stopwatch.StartNew();
            while (!ready() && watch.ElapsedMilliseconds < 3500) Pump(15);
            Require(ready(), message);
        }
    }
}
