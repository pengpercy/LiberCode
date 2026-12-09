using System.Net;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void OfflineSnapshotExport()
    {
        var dir = Directory.CreateTempSubdirectory("libercode-offline-copy-");
        var localFile = Path.Combine(dir.FullName, "offline.html");
        const string unrelated = "fixture-other-private-content";
        const string text = "Only the approved excerpt.\n<script>plain text</script>\nhttps://fixture.invalid/";
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(dir.FullName, "fixture.db"));
            store.WriteSetting("project.location:offline-fixture", dir.FullName);
            var existing = store.CreateThread("offline-fixture", "Private Project Label", "Private Conversation Label", Selection);
            var other = store.CreateThread("offline-fixture", "Private Project Label", unrelated, Selection);
            store.AppendTurn(other.ThreadId, unrelated, unrelated, Selection);
            var ws = new MainWindowViewModel(store) { ActiveThread = existing };
            ws.Settings.OpenPage("Providers");
            var pair = ws.Settings.DevicePairing;
            var window = new SettingsWindow { DataContext = ws.Settings, Width = 920, Height = 920 };
            window.Show();
            try
            {
                Pump(230);
                Activate(Control<Button>("ReviewLocalShare"));
                var owner = window.GetVisualDescendants().OfType<OfflineThreadExportView>().Single(item => item.IsEffectivelyVisible);
                var saver = typeof(OfflineThreadExportView).GetProperty("SavePathSelector", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var save = Control<Button>("SaveOfflineThreadCopy");
                var approve = Control<CheckBox>("ApproveOfflineThreadCopy");
                var excerpt = Control<TextBox>("ShareExcerpt");
                excerpt.Text = text;
                Pump(70);
                Require(!save.IsEnabled && !pair.Sharing, "opening local review starts no listener or offline export");
                approve.IsChecked = true;
                Pump(65);
                Require(save.IsEnabled && !pair.Approved, "offline export consent is separate from live device authorization");
                excerpt.Text += " edited";
                Pump(70);
                Require(!save.IsEnabled, "any body edit clears offline export consent");
                excerpt.Text = text;
                approve.IsChecked = true;
                Pump(80);

                var canceled = Path.Combine(dir.FullName, "should-not-exist.html");
                var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                saver.SetValue(owner, (Func<Task<string?>>)(() => pending.Task));
                Activate(save);
                Require(pair.OfflineExportBusy, "desktop save waits for the picker while retaining the approved snapshot identity");
                ws.ActiveThread = other;
                pending.SetResult(canceled);
                Wait(() => !pair.OfflineExportBusy, "picker resumed after scope change");
                Require(!File.Exists(canceled) && !pair.Reviewing && !pair.Sharing, "stale picker cannot save or share the old excerpt");

                ws.ActiveThread = existing;
                Activate(Control<Button>("ReviewLocalShare"));
                owner = window.GetVisualDescendants().OfType<OfflineThreadExportView>().Single(item => item.IsEffectivelyVisible);
                excerpt = Control<TextBox>("ShareExcerpt");
                excerpt.Text = text;
                Control<CheckBox>("ApproveOfflineThreadCopy").IsChecked = true;
                saver.SetValue(owner, (Func<Task<string?>>)(() => Task.FromResult<string?>(localFile)));
                Activate(Control<Button>("SaveOfflineThreadCopy"));
                Wait(() => File.Exists(localFile) && !pair.OfflineExportBusy, "actual export saves a complete local HTML file");
                var reopened = File.ReadAllText(localFile);
                Require(WebUtility.HtmlDecode(reopened).Contains(text, StringComparison.Ordinal) &&
                    !reopened.Contains("<script>", StringComparison.OrdinalIgnoreCase) &&
                    !reopened.Contains(existing.ThreadId, StringComparison.Ordinal) &&
                    !reopened.Contains("Private Conversation Label", StringComparison.Ordinal) &&
                    !reopened.Contains(unrelated, StringComparison.Ordinal) && !pair.Sharing,
                    "reopened artifact is inert approved text only, with no thread inventory or listener");
                Require(!Control<Button>("SaveOfflineThreadCopy").IsEnabled, "successful save consumes exact authorization");

                excerpt.Text = "different content";
                Control<CheckBox>("ApproveOfflineThreadCopy").IsChecked = true;
                Activate(Control<Button>("SaveOfflineThreadCopy"));
                Wait(() => !pair.OfflineExportBusy && pair.OfflineExportStatus.Length > 0, "existing-file refusal finishes");
                Require(File.ReadAllText(localFile) == reopened && !Directory.EnumerateFiles(dir.FullName, "*.tmp").Any(),
                    "no overwrite or temporary artifact on failed save");
            }
            finally
            {
                window.Close();
                ws.GetType().GetMethod("CloseOrchestration", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(ws, null);
                Pump(110);
            }

            Require(File.Exists(localFile) && WebUtility.HtmlDecode(File.ReadAllText(localFile)).Contains(text, StringComparison.Ordinal),
                "standalone offline copy reopens after the app window closes, without a session or cache");
            T Control<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>()
                .Single(item => item.Name == name && item.IsEffectivelyVisible);
            void Activate(Button button)
            {
                button.BringIntoView();
                Pump(100);
                Require(button.Focus() && button.IsEnabled, $"offline control is reachable: {button.Name}");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Pump(130);
            }
            static void Wait(Func<bool> condition, string label)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(6)) Pump(30);
                Require(condition(), label);
                Pump(70);
            }
        }
        finally { dir.Delete(recursive: true); }
        Console.WriteLine("Offline HTML: owner-only confirmation, stale-picker refusal, no clobber and reopened inert excerpt.");
    }
}
