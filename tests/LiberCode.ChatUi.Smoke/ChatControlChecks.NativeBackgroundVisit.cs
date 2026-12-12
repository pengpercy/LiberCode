using System.Reflection;
using System.Text.Json;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeBackgroundVisit()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Requires the opt-in Linux shell-free fixture.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        // Frozen ThreadVisitWatermark.browser.test.tsx:54. Only the in-process driver can observe these fixture turns.
        const string project = "background-visit-fixture";
        var root = Directory.CreateTempSubdirectory("libercode-background-visit-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(path);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
            var selection = new ModelSelection("fixture-background-visit", ProviderDriverKind.Codex, "fixture-model", "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline fixture", "", true, true,
                [new(selection.ModelId, "Fixture model", selection.Driver, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName));
            store.WriteSetting("providers.configured", JsonSerializer.Serialize(new List<ProviderInstanceInfo> { provider },
                LiberCodeJsonContext.Default.ListProviderInstanceInfo));
            store.WriteSetting($"project.location:{project}", root.FullName);
            var peer = store.CreateThread(project, "Fixture", "Manual unread", selection);
            var selected = store.CreateThread(project, "Fixture", "Background reply", selection);
            var vm = new MainWindowViewModel(store);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(SettingsViewModel).GetMethod("SyncProviders", hidden)!.Invoke(vm.Settings, [new SettingsProvider[] { new(provider) }]);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var driver = new SidebarDraftPromotionFixture();
            var router = (ProviderRouter)typeof(MainWindowViewModel).GetField("_providerRouter", hidden)!.GetValue(vm)!;
            ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;
            var window = new MainWindow { Width = 1250, Height = 830, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                Pump(170);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var send = composer.FindControl<Button>("PrimarySendButton")!;
                Click(window, Row(selected.ThreadId));
                vm.MarkUnread(peer);
                Send("Finish out of sight", 1);
                Require(vm.ActiveThread is { Status: ThreadStatus.Running } && !Unread(selected.ThreadId),
                    "the selected conversation is running, not manually marked unread");
                window.Hide();
                Pump(100);
                Require(!window.IsVisible, "the main window is genuinely hidden while the local run is outstanding");
                driver.Release.TrySetResult();
                Finished(1);
                Require(Unread(selected.ThreadId) && Unread(peer.ThreadId),
                    "a reply committed in a hidden window remains unread even though its conversation is selected");
                Pump(200);
                Require(Unread(selected.ThreadId), "passive UI updates do not consume that completion");
                window.Show();
                window.Activate();
                Await(() => window.IsVisible && window.IsActive && !Unread(selected.ThreadId) && Unread(peer.ThreadId),
                    "returning to the active window acknowledges the selected completion only");
                Require(!Dot(selected.ThreadId) && Dot(peer.ThreadId),
                    "the actual sidebar indicators reflect the visit and preserve the manually unread peer");
                Send("Finish in front", 2);
                Finished(2);
                Require(!Unread(selected.ThreadId) && Unread(peer.ThreadId),
                    "the same active window does not flag a foreground completion as unread");
                vm.MarkUnread(vm.ActiveThread!);
                window.Hide();
                Pump(80);
                window.Show();
                window.Activate();
                Pump(210);
                Require(Unread(selected.ThreadId) && Unread(peer.ThreadId) && driver.Requests.Count == 2 &&
                    driver.Requests.All(request => request.ConversationOwnerId == selected.ThreadId) &&
                    observer.GetThread(peer.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0,
                    "focus changes alone never consume manual unread marks, dispatch a turn or move a draft");
                Console.WriteLine("Native visit: hidden completion unread, visible visit acknowledged, explicit marks survive.");

                Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow row &&
                    row.Thread.ThreadId == id);
                bool Dot(string id) => Row(id).GetVisualDescendants().OfType<Ellipse>().Any(dot =>
                    dot.Width == 5 && dot.Height == 5 && dot.IsVisible);
                bool Unread(string id) => vm.RecentThreads.Concat(vm.RunningThreads).Concat(vm.SettledThreads).Single(row =>
                    row.Thread.ThreadId == id).IsUnread;
                void Send(string text, int count)
                {
                    Require(input.Focus() && vm.ActiveThread?.ThreadId == selected.ThreadId, "the exact composer owns this turn");
                    window.KeyTextInput(text);
                    Await(() => input.Text == text && send.IsEffectivelyEnabled && vm.SelectedProvider?.InstanceId == selection.InstanceId,
                        "the real composer is ready with the in-process driver only");
                    Click(window, send);
                    Await(() => driver.Requests.Count == count, "the controlled turn reached the local fixture");
                }
                void Finished(int count)
                {
                    Await(() => vm.ActiveThread is { Status: ThreadStatus.Completed } current &&
                        current.ThreadId == selected.ThreadId && current.Turns.Count == count &&
                        observer.GetThread(selected.ThreadId)?.Turns.LastOrDefault()?.Execution?.Status == ThreadStatus.Completed,
                        "the owned local reply settled and was confirmed by another SQLite connection");
                    Pump(160);
                }
            }
            finally
            {
                driver.Release.TrySetResult();
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
        static void Await(Func<bool> ready, string reason)
        {
            for (var i = 0; i < 325 && !ready(); i++) Pump(20);
            Require(ready(), reason);
        }
    }
}
