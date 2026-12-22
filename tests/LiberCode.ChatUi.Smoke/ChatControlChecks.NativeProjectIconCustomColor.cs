using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeProjectIconCustomColor()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-project-icon-rgb";
        const string key = "project.icon:" + project;
        const string initial = "#2563eb";
        using var directory = new TempInspectorFindDirectory();
        var root = directory.Root.CreateSubdirectory("owned");
        var db = Path.Combine(directory.Root.FullName, "project-icon.db");
        string threadId;
        using (var store = new SqliteOrchestrationEngine(db))
        {
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root.FullName);
            var seed = new ProjectIconAppearance(ProjectIconKind.Monogram, "LC", "blue");
            store.WriteSetting(key, (string)typeof(ProjectIconAppearance).GetMethod("Serialize", hidden)!.Invoke(seed, null)!);
            threadId = store.CreateThread(project, "LiberCode", "Color fixture", Selection).ThreadId;
        }
        Check(reopened: false);
        Check(reopened: true);
        Console.WriteLine("Native project icon RGB accepted: live hue and invalid-input guard, exact persistence and four frozen HSV round-trips.");

        void Check(bool reopened)
        {
            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(threadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var window = new MainWindow { Width = 1200, Height = 880, DataContext = vm };
            SettingsWindow? settings = null;
            try
            {
                window.Show();
                window.Activate();
                ProjectOption? owner = null;
                WaitFor(() => (owner = vm.Projects.SingleOrDefault(p => p.Id == project)) is not null &&
                    vm.ActiveThread?.ThreadId == threadId, "real workspace mounted the exact isolated project");
                var before = observer.ReadSetting(key);
                Require(owner!.CustomIcon?.Color == (reopened ? initial : "blue") && before is not null,
                    "the project icon is loaded from existing durable settings");
                typeof(MainWindowViewModel).GetMethod("OpenProjectSettings", hidden)!.Invoke(vm, [owner]);
                WaitFor(() => (settings = window.OwnedWindows.OfType<SettingsWindow>()
                    .SingleOrDefault(w => w.IsVisible)) is not null, "real owned project Settings opened");
                Button? choose = null;
                WaitFor(() => (choose = settings!.GetVisualDescendants().OfType<Button>()
                    .SingleOrDefault(btn => btn.IsEffectivelyVisible &&
                        AutomationProperties.GetName(btn) is "选择项目图标" or "Choose project icon")) is not null,
                    "project settings exposes its actual choose icon action");
                choose!.BringIntoView();
                Pump(100);
                Click(settings!, choose);
                Control? picker = null;
                WaitFor(() => (picker = settings!.GetVisualDescendants().OfType<Control>()
                    .SingleOrDefault(w => w.IsEffectivelyVisible && w.GetType().FullName == "LiberCode.Views.ProjectIconPicker")) is not null, "actual picker is mounted");
                var save = picker!.GetVisualDescendants().OfType<Button>()
                    .Single(btn => btn.Content is "保存图标" or "Save icon");
                WaitFor(() => save.IsEffectivelyEnabled && save.IsEffectivelyVisible,
                    "existing standard monogram is available before checking custom controls");
                Console.WriteLine("Native project icon RGB preflight: exact isolated project and existing monogram picker mounted.");
                var field = picker.GetVisualDescendants().OfType<TextBox>()
                    .SingleOrDefault(control => control.Name == "ProjectIconCustomColor");
                var hue = picker.GetVisualDescendants().OfType<Slider>()
                    .SingleOrDefault(control => control.Name == "ProjectIconCustomHue");
                Require(field is not null && hue is not null,
                    "W1186 red: mounted project icon picker must provide real custom color and hue controls");
                var preview = (ProjectBadge)picker.GetType().GetField("_monogramPreview", hidden)!.GetValue(picker)!;
                if (reopened)
                {
                    Require(field!.Text == initial && MatchesPreview(initial, Color.FromRgb(37, 99, 235)) &&
                        owner.CustomIcon?.Kind == ProjectIconKind.Monogram,
                        "exact selected color is restored after reopening actual SQLite, workspace and picker");
                    return;
                }

                TypeHex("#2563EB");
                WaitFor(() => hue!.IsEffectivelyEnabled && save.IsEffectivelyEnabled &&
                    MatchesPreview(initial, Color.FromRgb(37, 99, 235)),
                    "normalizing text shows the exact actual project badge color");
                var originalHue = hue!.Value;
                hue.Value = 0;
                WaitFor(() => field!.Text == "#eb2525" && MatchesPreview("#eb2525", Color.FromRgb(235, 37, 37)),
                    "actual hue editing invokes the bundled HSV conversion and immediately updates preview");
                hue.Value = originalHue;
                WaitFor(() => field!.Text == initial && MatchesPreview(initial, Color.FromRgb(37, 99, 235)),
                    "restoring precise hue preserves the exact initially supplied channels");
                TypeHex("#2563EG");
                WaitFor(() => !save.IsEffectivelyEnabled && !hue.IsEffectivelyEnabled &&
                    observer.ReadSetting(key) == before, "invalid input cannot modify settings or be saved");
                TypeHex("#11223344");
                Require(!save.IsEffectivelyEnabled && !hue.IsEffectivelyEnabled && observer.ReadSetting(key) == before,
                    "eight-digit alpha forms cannot be stored in the opaque RGB setting");
                TypeHex("#2563EB");
                WaitFor(() => save.IsEffectivelyEnabled && MatchesPreview(initial, Color.FromRgb(37, 99, 235)),
                    "correcting invalid input re-enables save without a route change");
                save.BringIntoView();
                Pump(100);
                WaitFor(() => save.IsEffectivelyEnabled && save.IsEffectivelyVisible &&
                    settings!.InputHitTest(Center(save, settings)) is Avalonia.Visual hit &&
                    (ReferenceEquals(save, hit) || save.IsVisualAncestorOf(hit)),
                    "real color Save owns its physical hit point inside the Settings sheet");
                Click(settings!, save);
                WaitFor(() => owner.CustomIcon is { Color: initial } &&
                    (observer.ReadSetting(key)?.Contains(initial, StringComparison.Ordinal) ?? false),
                    "the physical Save persists exact canonical RGB");
                WaitFor(() => !settings!.GetVisualDescendants().Any(v => ReferenceEquals(v, picker)),
                    "successful Save removes the actual picker from the Settings visual tree");
                Require(observer.GetThread(threadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0,
                    "the product preferences path never submits a conversation");

                var helper = typeof(ProjectIconAppearance).Assembly.GetType("LiberCode.ViewModels.ProjectIconCustomColor", true)!;
                const BindingFlags methods = BindingFlags.Static | BindingFlags.NonPublic;
                foreach (var vector in new[] { "#000000", "#ff0000", "#00ff00", initial })
                {
                    var args = new object?[] { vector, default(Color) };
                    Require(helper.GetMethod("TryRead", methods)!.Invoke(null, args) is true && args[1] is Color,
                        "production parser accepts exactly an upstream opaque RGB vector");
                    var result = ((Color)args[1]!).ToHsv().ToRgb();
                    Require(Equals(helper.GetMethod("Format", methods)!.Invoke(null, [result]), vector),
                        "the actual RGB to HSV to RGB converter retains this exact upstream vector");
                }

                void TypeHex(string hex)
                {
                    field!.BringIntoView();
                    Pump(80);
                    Require(field.IsFocused || field.Focus(), "custom RGB field accepts native input");
                    field.SelectAll();
                    settings!.KeyTextInput(hex);
                    WaitFor(() => field.Text == hex, "typed hex updates actual custom field");
                }

                bool MatchesPreview(string color, Color rgb) => preview.Appearance?.Color == color &&
                    typeof(ProjectBadge).GetMethod("IconBrush", hidden)!.Invoke(preview, null) is SolidColorBrush brush &&
                    brush.Color == rgb;
            }
            finally
            {
                settings?.Close();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
    }
}
