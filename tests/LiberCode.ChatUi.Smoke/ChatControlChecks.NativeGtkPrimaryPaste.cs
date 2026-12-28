using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

// The synthetic primary clipboard is only an identity witness. Any access
// to its contents would be a fixture failure. Native Ctrl+V uses the real
// Headless default clipboard instead.
public class NativeGtkPrimaryClipboardIdentity : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        throw new InvalidOperationException("The primary identity fixture must not read clipboard data.");
}

internal static partial class ChatControlChecks
{
    internal static void NativeGtkPrimaryPaste()
    {
        const BindingFlags hidden = BindingFlags.Static | BindingFlags.NonPublic;
        Require(OperatingSystem.IsLinux(), "GTK preference fixture is Linux-only");
        var helper = typeof(MainWindow).Assembly.GetType("LiberCode.Helpers.GtkPrimaryPaste");
        var install = helper?.GetMethod("AttachDisabledGuard", hidden);
        var field = new TextBox { Width = 300, Height = 36 };
        var window = new Window { Width = 420, Height = 160, Content = field };
        var primary = DispatchProxy.Create<IClipboard, NativeGtkPrimaryClipboardIdentity>();
        IClipboard? projectedPrimary = primary;
        Func<TopLevel, IClipboard?> resolve = owner => ReferenceEquals(owner, window) ? projectedPrimary : null;
        var events = 0;
        field.PastingFromClipboard += (_, _) => events++;
        // The actual routed class handler is installed with a synthetic
        // platform primary identity; Headless does not pretend to be X11.
        install?.Invoke(null, [resolve]);
        window.Show(); window.Activate();
        try
        {
            WaitFor(() => field.IsEffectivelyVisible && (field.IsFocused || field.Focus()) &&
                ReferenceEquals(TopLevel.GetTopLevel(field), window), "actual native textbox owns the paste input");
            var ordinary = window.Clipboard ?? throw new InvalidOperationException("Expected actual Headless system clipboard.");
            ordinary.SetTextAsync("ordinary physical paste").GetAwaiter().GetResult();
            window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
            window.KeyRelease(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
            WaitFor(() => field.Text == "ordinary physical paste" && events == 1,
                "actual Ctrl+V from the system clipboard works with exactly one native paste event");
            Require(ReferenceEquals(window.Clipboard, ordinary), "actual ordinary clipboard identity remains stable");
            Console.WriteLine("Native GTK primary paste preflight: actual mounted TextBox and physical ordinary system clipboard paste, distinct synthetic primary event identity.");

            var request = new PastingFromClipboardEventArgs(TextBox.PastingFromClipboardEvent, primary);
            field.RaiseEvent(request);
            if (install is null && !request.Handled && events == 2 && field.Text == "ordinary physical paste")
                Console.WriteLine("Native GTK primary paste old outcome: actual control accepted ordinary Ctrl+V and left the distinct primary event unhandled.");
            Require(request.Handled && events == 1 && field.Text == "ordinary physical paste",
                "GTK primary paste red: disabled preference must handle only the distinct primary clipboard event before the editor callback");
            // Neither an unknown/missing primary identity nor a platform
            // alias of the ordinary clipboard authorizes suppressing a paste.
            projectedPrimary = ordinary;
            var alias = new PastingFromClipboardEventArgs(TextBox.PastingFromClipboardEvent, ordinary);
            field.RaiseEvent(alias);
            Require(!alias.Handled && events == 2, "alias of ordinary clipboard cannot be mistaken for primary selection");
            projectedPrimary = null;
            var absent = new PastingFromClipboardEventArgs(TextBox.PastingFromClipboardEvent, primary);
            field.RaiseEvent(absent);
            Require(!absent.Handled && events == 3, "missing primary clipboard identity cannot suppress another paste source");
            projectedPrimary = primary;
            field.SelectAll();
            ordinary.SetTextAsync("ordinary paste still works").GetAwaiter().GetResult();
            window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
            window.KeyRelease(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
            WaitFor(() => field.Text == "ordinary paste still works" && events == 4,
                "ordinary physical Ctrl+V remains available after distinct primary refusal");
            Console.WriteLine("Native GTK primary paste routed guard: distinct synthetic primary event handled before editor callback, absent and aliased identity refused suppression, physical ordinary Ctrl+V retained.");

            var environment = new Dictionary<string, string?>
            {
                ["HOME"] = "/fixture/home", ["XDG_CONFIG_HOME"] = "/fixture/config",
                ["XDG_RUNTIME_DIR"] = "/fixture/runtime", ["DBUS_SESSION_BUS_ADDRESS"] = "unix:path=/fixture/bus",
                ["DCONF_PROFILE"] = "fixture-profile", ["LANG"] = "C.UTF-8", ["PATH"] = "/fixture/untrusted",
                ["LD_LIBRARY_PATH"] = "/fixture/loader", ["LD_PRELOAD"] = "/fixture/preload",
                ["GIO_EXTRA_MODULES"] = "/fixture/modules", ["GSETTINGS_SCHEMA_DIR"] = "/fixture/schemas",
                ["GSETTINGS_BACKEND"] = "fixture", ["XDG_DATA_DIRS"] = "/fixture/data",
                ["XDG_CONFIG_DIRS"] = "/fixture/system-config", ["APPDIR"] = "/fixture/appimage"
            };
            helper!.GetMethod("ConfigureReaderEnvironment", hidden)!.Invoke(null, [environment]);
            Require(environment.Count == 9 && environment["HOME"] == "/fixture/home" &&
                environment["XDG_CONFIG_HOME"] == "/fixture/config" && environment["XDG_RUNTIME_DIR"] == "/fixture/runtime" &&
                environment["DBUS_SESSION_BUS_ADDRESS"] == "unix:path=/fixture/bus" &&
                environment["DCONF_PROFILE"] == "fixture-profile" && environment["LANG"] == "C.UTF-8" &&
                environment["PATH"] == "/usr/bin:/bin" && environment["XDG_DATA_DIRS"] == "/usr/local/share:/usr/share" &&
                environment["XDG_CONFIG_DIRS"] == "/etc/xdg",
                "fixed system reader environment preserves local preference/session identity but rejects loader and schema overrides");
            Console.WriteLine("Native GTK primary paste environment: fixed system paths, exact local session identity, loader and schema overrides excluded.");
            var read = helper.GetMethod("ReadEnabledAsync", hidden)!;
            var gsettings = new[] { "get", "org.gnome.desktop.interface", "gtk-enable-primary-paste" };
            var dconf = new[] { "read", "/org/gnome/desktop/interface/gtk-enable-primary-paste" };
            Check("ubuntu:GNOME", (_, _, _) => Task.FromResult<string?>("false\n"), false, ["gsettings"]);
            Check("ubuntu:GNOME", (_, _, _) => Task.FromResult<string?>("true\n"), true, ["gsettings"]);
            Check("ubuntu:GNOME", (_, _, _) => Task.FromResult<string?>(""), true, ["gsettings"]);
            Check("ubuntu:GNOME", (_, _, _) => Task.FromException<string?>(new IOException("fixture unavailable")),
                true, ["gsettings"]);
            Check("ubuntu:GNOME", (_, _, _) => Task.FromResult<string?>("False\n"), true, ["gsettings"]);
            Check("ubuntu:GNOME", (_, _, _) => Task.FromException<string?>(new InvalidDataException("fixture oversized output")),
                true, ["gsettings"]);
            Check("KDE", (_, _, _) => Task.FromResult<string?>("false\n"), false, ["dconf"]);
            Check("KDE", (_, _, _) => Task.FromResult<string?>(""), true, ["dconf"]);
            Check("KDE", (command, _, _) => command == "dconf"
                ? Task.FromException<string?>(new IOException("fixture dconf unavailable"))
                : Task.FromResult<string?>("false\n"), false, ["dconf", "gsettings"]);
            Check(null, (_, _, _) => Task.FromResult<string?>(null), true, ["dconf", "gsettings"]);
            var hanging = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var beforeTimeout = System.Diagnostics.Stopwatch.StartNew();
            Check("KDE", (_, _, _) => hanging.Task, true, ["dconf"]);
            Require(beforeTimeout.Elapsed >= TimeSpan.FromSeconds(1.5) &&
                beforeTimeout.Elapsed < TimeSpan.FromSeconds(5), "one bounded two-second preference read does not start a second reader after timeout");
            Console.WriteLine("Native GTK primary paste preference vectors: exact false only, GNOME gsettings, non-GNOME dconf unset versus failure fallback, unavailable and bounded timeout stay enabled.");
            Console.WriteLine("Native GTK primary paste accepted: exact frozen preference vectors and native routed clipboard identity guard, ordinary Ctrl+V unaffected.");

            void Check(string? desktop, Func<string, string[], CancellationToken, Task<string?>> response,
                bool expected, string[] expectedCommands)
            {
                var commands = new List<string>();
                Func<string, string[], CancellationToken, Task<string?>> query = (command, arguments, token) =>
                {
                    commands.Add(command);
                    Require(arguments.SequenceEqual(command == "gsettings" ? gsettings : dconf),
                        "only the exact frozen read-only preference command arguments are requested");
                    return response(command, arguments, token);
                };
                var result = ((Task<bool>)read.Invoke(null, [desktop, query])!).GetAwaiter().GetResult();
                Require(result == expected && commands.SequenceEqual(expectedCommands),
                    "the exact selected synthetic reader and GTK enabled value agree with the frozen vector");
            }
        }
        finally { window.Close(); }
    }
}
