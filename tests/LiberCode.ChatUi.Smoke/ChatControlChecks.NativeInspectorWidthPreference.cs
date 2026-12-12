using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeInspectorWidthPreference()
    {
        var dir = Directory.CreateTempSubdirectory("libercode-inspector-width-");
        try
        {
            var path = Path.Combine(dir.FullName, "fixture.sqlite");
            using var db = new SqliteOrchestrationEngine(path);
            var thread = db.CreateThread("width-fixture", "Fixture", "Inspector width", Selection);
            const string key = "desktop.inspector-width";
            const string draft = "An untouched draft";
            db.WriteComposerDraft(thread.ThreadId, draft);
            double preferred;
            var owner = Open(db, 1600);
            try
            {
                var before = Track(owner);
                Require(before >= 500 && db.ReadSetting(key) is null, "the untouched wider window uses its responsive default");
                owner.Width = 900;
                Pump(220);
                Require(Track(owner) < before && db.ReadSetting(key) is null, "narrowing before the first drag never creates a saved width");
                owner.Width = 1600;
                Pump(220);
                Require(Math.Abs(Track(owner) - before) < 1, "the default inspector grows back with available space");

                var handle = owner.FindControl<Border>("InspectorResizeHandle")!;
                Require(handle.IsEffectivelyVisible, "the actual native inspector resize handle is mounted");
                var hit = Center(handle, owner);
                var end = new Point(hit.X - 100, hit.Y);
                owner.MouseMove(hit);
                owner.MouseDown(hit, MouseButton.Left);
                owner.MouseMove(end, RawInputModifiers.LeftMouseButton);
                Pump(100);
                preferred = Track(owner);
                Require(preferred >= before + 80 && db.ReadSetting(key) is null,
                    "a real splitter drag grows the pane but does not save while still captured");
                owner.MouseUp(end, MouseButton.Left);
                Pump(270);
                Require(double.TryParse(db.ReadSetting(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var saved) &&
                    Math.Abs(saved - preferred) < 1 && Math.Abs(Track(owner) - preferred) < 1,
                    "releasing the actual inspector splitter durably commits the user width");
                owner.Width = 900;
                Pump(230);
                Require(Track(owner) < preferred && db.ReadSetting(key) == saved.ToString("R", CultureInfo.InvariantCulture),
                    "narrowing temporarily clamps presentation without overwriting the chosen width");
            }
            finally { Close(owner); }
            using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var newWindow = Open(reopened, 1500);
            try
            {
                Require(Math.Abs(Track(newWindow) - preferred) < 1,
                    "a new native window with a new workspace and SQLite reader restores the override");
                Require(reopened.ReadComposerDraft(thread.ThreadId) == draft &&
                    reopened.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                    reopened.ReadComposerQueue().Count == 0, "presentation changes do not touch or send the draft");
            }
            finally { Close(newWindow); }
            Console.WriteLine("Native inspector width follows responsive bounds and persists an explicit drag on release.");

            MainWindow Open(SqliteOrchestrationEngine store, double width)
            {
                var vm = new MainWindowViewModel(store)
                {
                    ActiveThread = store.GetThread(thread.ThreadId),
                    IsRightPanelOpen = true
                };
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(vm.Settings, null);
                var window = new MainWindow { Width = width, Height = 750, DataContext = vm };
                window.Show();
                Pump(250);
                return window;
            }

            static double Track(MainWindow window) => window.FindControl<Grid>("PaneGrid")!.ColumnDefinitions[2].Width.Value;

            static void Close(MainWindow window)
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(window.DataContext, null);
            }
        }
        finally { dir.Delete(recursive: true); }
    }
}
