using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLinuxMicrophonePicker()
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("The native microphone settings fixture requires Linux.");

        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string key = "composer.voice.linuxMicrophone.v1";
        const string savedLabel = "USB Mic";
        const string requestedPrefix = "v1:0123456789abcdef0123456789abcdef:device:USB:7:";
        const string language = "de";
        using var fixture = new TempInspectorFindDirectory();
        var path = Path.Combine(fixture.Root.FullName, "fixture.db");
        using var store = new SqliteOrchestrationEngine(path);
        using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSetting("providers.enableUpdateChecks", "false");
        store.WriteSetting("providers.configured", "[]");
        store.WriteSetting("client.composer.voiceLanguage", language);
        var requested = requestedPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(savedLabel));
        var conditionalWrite = typeof(SqliteOrchestrationEngine).GetMethod("TryWriteLinuxMicrophonePreference");
        // The old executable lacks the new preference API. Still present the
        // identical recognizable saved preference at the old Settings red.
        string initial;
        if (conditionalWrite is null)
        {
            store.WriteSetting(key, requested);
            initial = requested;
        }
        else initial = (string?)conditionalWrite.Invoke(store, [null, requested])
            ?? throw new InvalidOperationException("The production exact preference seed was not persisted.");
        Require(reader.ReadSetting(key) == initial, "the preferred fixture microphone already has a durable owner");

        var vm = new MainWindowViewModel(store);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
        vm.Settings.OpenPage("Chat");
        var window = new SettingsWindow { DataContext = vm.Settings, Width = 1050, Height = 900 };
        try
        {
            window.Show();
            window.Activate();
            WaitFor(() => window.GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsEffectivelyVisible &&
                c.DataContext is SettingRowViewModel { Name: "本机听写语言" }),
                "the actual Chat Settings and adjacent local dictation language row are mounted");
            Console.WriteLine("Native microphone preflight: real Chat Settings and adjacent Dictation language are mounted with a saved microphone.");
            var picker = window.GetVisualDescendants().OfType<ComboBox>().SingleOrDefault(c =>
                c.Name == "LinuxMicrophonePicker" && c.IsEffectivelyVisible);
            Require(picker is not null,
                "W1198 red: Chat Settings must show the actual Linux microphone picker for a saved device");

            var inventoryType = typeof(ComposerMediaCapture).Assembly
                .GetType("LiberCode.Core.Composer.LinuxMicrophoneInventory", throwOnError: true)!;
            typeof(ChatControlChecks).GetMethod(nameof(ExerciseLinuxMicrophonePicker), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(inventoryType).Invoke(null, [vm.Settings, window, picker!, reader, key, initial, savedLabel]);
            Console.WriteLine("Native microphone accepted: pending, anonymous, matching and confirmed absent inventory keep honest durable preference.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
        }
    }

    private static void ExerciseLinuxMicrophonePicker<TInventory>(SettingsViewModel settings, SettingsWindow window,
        ComboBox picker, SqliteOrchestrationEngine reader, string key, string initial, string savedLabel)
        where TInventory : class
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string liveLabel = "USB Mic (Live)";
        const string builtInLabel = "Built-in Mic";
        var parser = typeof(TInventory).Assembly.GetType("LiberCode.Core.Composer.LinuxDictationMicrophones", throwOnError: true)!
            .GetMethod("Parse")!;
        TInventory Inventory(string pcm, string? id)
        {
            using var input = new StringReader(pcm);
            return (TInventory)parser.Invoke(null, [input, (Func<int, string?>)(_ => id), true])!;
        }

        var pending = new List<TaskCompletionSource<TInventory>>();
        var tokens = new List<CancellationToken>();
        try
        {
            Func<CancellationToken, Task<TInventory>> fake = token =>
            {
                tokens.Add(token);
                var handoff = new TaskCompletionSource<TInventory>(TaskCreationOptions.RunContinuationsAsynchronously);
                pending.Add(handoff);
                return handoff.Task;
            };
            typeof(SettingsViewModel).GetMethod("ConfigureLinuxMicrophoneInventory", hidden)!.Invoke(settings, [fake]);
            var apply = RealButton("ApplyLinuxMicrophonePicker");
            picker.BringIntoView();
            Pump(160);
            Require(AutomationProperties.GetName(picker) is "Microphone" or "麦克风",
                "the mounted control has the localized microphone accessibility name");

            Refresh(1);
            Require(!picker.IsEffectivelyEnabled && !apply.IsEffectivelyEnabled && Shows(savedLabel) && Unchanged(),
                "the exact saved label is visible while real enumeration is pending and both choice and apply are disabled");
            pending[0].SetResult(Inventory("00-07: Anonymous input : Unknown : capture 1\n", null));
            WaitFor(() => picker.IsEffectivelyEnabled && apply.IsEffectivelyEnabled && Shows(savedLabel) && Unchanged(),
                "an explicitly anonymous/incomplete inventory cannot evict the real selected saved option");

            var at = Center(picker, window);
            Require(window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, picker) || picker.IsVisualAncestorOf(hit)),
                "the actual microphone picker owns its physical opener");
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            ComboBoxItem? item = null;
            WaitFor(() => picker.IsDropDownOpen && (item = OpenedChoice(savedLabel)) is
                { IsSelected: true, Bounds.Width: > 0, Bounds.Height: > 0 },
                "the real native popup shows the saved choice selected and physically selectable even without inventory IDs");
            var optionHost = TopLevel.GetTopLevel(item!) ?? throw new InvalidOperationException("The option is not mounted.");
            var optionAt = item!.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), optionHost)
                ?? throw new InvalidOperationException("The mounted option has no physical pointer position.");
            Require(optionHost.InputHitTest(optionAt) is Visual optionHit &&
                (ReferenceEquals(optionHit, item) || item.IsVisualAncestorOf(optionHit)), "the saved option owns the popup pointer target");
            optionHost.MouseMove(optionAt);
            optionHost.MouseDown(optionAt, MouseButton.Left);
            optionHost.MouseUp(optionAt, MouseButton.Left);
            WaitFor(() => !picker.IsDropDownOpen && Shows(savedLabel) && Unchanged(),
                "clicking the saved option closes the actual popup without overwriting the stored preference");
            Click(window, apply);
            Require(Shows(savedLabel) && Unchanged(), "applying the already-saved exact identity is idempotent");

            Refresh(2);
            pending[1].SetResult(Inventory("00-07: USB Mic (Live) : USB Audio : capture 1\n", "USB"));
            WaitFor(() => picker.IsEffectivelyEnabled && Shows(liveLabel) && Unchanged(),
                "a complete matching identity updates only the presented live label and never writes behind the user's back");

            Refresh(3);
            pending[2].SetResult(Inventory("01-00: Built-in Mic : Integrated Audio : capture 1\n", "BuiltIn"));
            WaitFor(() => picker.IsEffectivelyEnabled && (Shows("System default") || Shows("系统默认")) &&
                picker.Items.Cast<object>().Any(option => Label(option) == builtInLabel) && Unchanged(),
                "authoritative absence shows the real default and available built-in option without forgetting the saved microphone");

            // A projected fallback was just shown without persisting. Only
            // a physically hit explicit Apply is allowed to adopt default.
            var applyAt = Center(apply, window);
            Require(window.InputHitTest(applyAt) is Visual applyHit &&
                (ReferenceEquals(applyHit, apply) || apply.IsVisualAncestorOf(applyHit)),
                "the real Apply button owns its physical hit");
            Click(window, apply);
            WaitFor(() => reader.ReadSetting(key) is { } changed &&
                changed != initial && changed.EndsWith(":default", StringComparison.Ordinal) &&
                reader.ReadSetting("client.composer.voiceLanguage") == "de" &&
                (Shows("System default") || Shows("系统默认")),
                "only explicit real Apply persists System default; original language stays unchanged");
        }
        finally
        {
            // Invalidate before locally cancelling held continuations so the
            // production async-void caller observes its expected cancellation.
            typeof(SettingsViewModel).GetMethod("EndLinuxMicrophoneRefresh", hidden)!.Invoke(settings, []);
            for (var i = 0; i < pending.Count; i++) pending[i].TrySetCanceled(tokens[i]);
        }

        void Refresh(int expected)
        {
            var button = RealButton("RefreshLinuxMicrophonePicker");
            button.BringIntoView();
            Pump(100);
            var p = Center(button, window);
            Require(window.InputHitTest(p) is Visual hit && (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                "the real Refresh button owns its mouse click");
            Click(window, button);
            WaitFor(() => pending.Count == expected, "the actual Refresh button reaches only the owning fake async enumerator");
            Require(Unchanged(), "refresh start never changes the durable choice or shows an unplugged warning");
        }

        Button RealButton(string name) => window.GetVisualDescendants().OfType<Button>().Single(b =>
            b.Name == name && b.IsEffectivelyVisible);
        bool Shows(string value) => !picker.IsDropDownOpen && Label(picker.SelectedItem) == value &&
            picker.GetVisualDescendants().OfType<TextBlock>().Any(tb =>
                tb.IsEffectivelyVisible && tb.Bounds.Width > 0 && tb.Text == value);
        ComboBoxItem? OpenedChoice(string label) => window.OpenedPopups.Select(p => p.Child).OfType<Visual>()
            .SelectMany(v => v.GetVisualDescendants()).Concat(picker.GetVisualDescendants()).OfType<ComboBoxItem>()
            .Distinct().SingleOrDefault(i => i.IsEffectivelyVisible && Label(i.Content) == label);
        bool Unchanged() => reader.ReadSetting(key) == initial && reader.ReadSetting("client.composer.voiceLanguage") == "de" &&
            !window.GetVisualDescendants().OfType<TextBlock>().Any(tb => tb.IsEffectivelyVisible &&
                (tb.Text?.Contains("unplugged", StringComparison.OrdinalIgnoreCase) == true ||
                 tb.Text?.Contains("拔出", StringComparison.Ordinal) == true ||
                 tb.Text?.Contains("已断开", StringComparison.Ordinal) == true));
        static string? Label(object? option) => option?.GetType().GetProperty("Label")?.GetValue(option) as string;
    }
}
