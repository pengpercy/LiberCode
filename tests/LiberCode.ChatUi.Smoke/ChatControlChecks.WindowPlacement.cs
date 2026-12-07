using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void WindowPlacement()
    {
        var root = Directory.CreateTempSubdirectory("lc-window-placement-");
        var path = Path.Combine(root.FullName, "sizes.json");
        var placement = typeof(LiberCode.App).Assembly.GetType("LiberCode.Helpers.DesktopWindowPlacement")!;
        var kind = placement.GetNestedType("Kind", BindingFlags.NonPublic)!;
        var prepare = placement.GetMethod("Prepare", BindingFlags.NonPublic | BindingFlags.Static)!;
        void Prepare(Window window, string key, Window? owner = null) =>
            prepare.Invoke(null, [window, Enum.Parse(kind, key), owner, path]);

        // Headless uses Avalonia's normal platform resize callback, including its User reason.
        var resize = typeof(IWindowImpl).GetMethod("Resize", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        void Resize(Window window, Size size) => resize.Invoke(window.PlatformImpl, [size, WindowResizeReason.User]);

        try
        {
            var main = new Window { Width = 620, Height = 420, MinWidth = 400, MinHeight = 250 };
            Prepare(main, "Main");
            main.Show();
            Pump(80);
            CheckCentered(main);
            main.Position = new PixelPoint(20, 20);
            Resize(main, new Size(740, 515));
            Pump(80);
            Require(main.ClientSize == new Size(740, 515), "test uses a native window resize");

            var settings = new Window { Width = 510, Height = 350 };
            Prepare(settings, "Settings", main);
            settings.Show(main);
            Pump(80);
            CheckCentered(settings);
            Resize(settings, new Size(566, 375));
            Pump(80);
            settings.Close();

            main.WindowState = WindowState.Maximized;
            Resize(main, new Size(1000, 700));
            Pump(80);
            main.Close();

            using (var document = JsonDocument.Parse(File.ReadAllText(path)))
            {
                Require(document.RootElement.GetProperty("Main")[0].GetDouble() == 740 &&
                    document.RootElement.GetProperty("Main")[1].GetDouble() == 515,
                    "last normal size is saved, not the maximized geometry");
                Require(document.RootElement.GetProperty("Settings")[0].GetDouble() == 566 &&
                    document.RootElement.EnumerateObject().Count() == 2, "dimensions are independent and no coordinates are stored");
            }

            var reopened = new Window { Width = 600, Height = 400 };
            Prepare(reopened, "Main");
            reopened.Show();
            Pump(80);
            Require(reopened.ClientSize == new Size(740, 515), "a newly created main window restores the saved dimensions");
            CheckCentered(reopened);

            var reopenedSettings = new Window { Width = 510, Height = 350 };
            Prepare(reopenedSettings, "Settings", reopened);
            Require(reopenedSettings.Width == 566 && reopenedSettings.Height == 375,
                "reopened settings does not borrow main dimensions");
            reopenedSettings.Show(reopened);
            reopenedSettings.Close();
            reopened.Close();

            File.WriteAllText(path, """{"Main":[12000,9000],"Settings":[false,20]}""");
            var smaller = new Window { Width = 620, Height = 420 };
            Prepare(smaller, "Main");
            var screen = smaller.Screens.Primary!;
            Require(smaller.Width <= screen.WorkingArea.Width / screen.Scaling &&
                smaller.Height <= screen.WorkingArea.Height / screen.Scaling, "restored size fits a smaller monitor");
            smaller.Show();
            smaller.Close();
            using (var original = JsonDocument.Parse(File.ReadAllText(path)))
                Require(original.RootElement.GetProperty("Main")[0].GetDouble() == 12000,
                    "only opening on a smaller monitor does not overwrite the intentional size");

            var fixedSize = new Window { CanResize = false, SizeToContent = SizeToContent.Height, Width = 340 };
            Prepare(fixedSize, "Main");
            Require(fixedSize.Width == 340 && fixedSize.SizeToContent == SizeToContent.Height &&
                fixedSize.WindowStartupLocation == WindowStartupLocation.CenterScreen,
                "fixed-size dialogs center without taking the stored size or losing auto-height");
            fixedSize.Show();
            fixedSize.Close();

            File.WriteAllText(path, "not JSON");
            var fallback = new Window { Width = 620, Height = 420 };
            Prepare(fallback, "Settings");
            Require(fallback.Width == 620 && fallback.Height == 420, "malformed geometry is ignored");
            fallback.Show();
            fallback.Close();
        }
        finally { root.Delete(recursive: true); }

        Console.WriteLine("Window placement: screen-centered on show, independent persistent normal sizes, fixed dialogs auto-size.");
    }

    private static void CheckCentered(Window window)
    {
        var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary!;
        var pixels = PixelSize.FromSize(window.ClientSize, screen.Scaling);
        var expected = screen.WorkingArea.CenterRect(new PixelRect(pixels)).Position;
        Require(Math.Abs(expected.X - window.Position.X) <= 2 && Math.Abs(expected.Y - window.Position.Y) <= 2,
            $"native window centered: expected {expected}, got {window.Position}");
    }
}
