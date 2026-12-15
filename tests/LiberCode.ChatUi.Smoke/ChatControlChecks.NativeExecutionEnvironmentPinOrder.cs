using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeExecutionEnvironmentPinOrder()
    {
        // Frozen BranchToolbarEnvironmentSelector.browser.test.tsx:109, case 649b02e6a35dbe53.
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The SSH audit fixture uses a shell shim.");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string setting = "composer.executionEnvironmentPins.v1";
        const string localId = "fixture-local";
        const string vpsId = "fixture-vps";
        const string studioId = "fixture-studio";
        const string studioBackupId = "fixture-studio-backup";
        const string vpsHost = "vps-fixture.invalid";
        const string studioHost = "studio-fixture.invalid";
        const string localDraft = "Keep this in the local draft";
        var root = Directory.CreateTempSubdirectory("native-route-pin-");
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        var oldMarker = Environment.GetEnvironmentVariable("LIBERCODE_PIN_FIXTURE_SSH_MARKER");
        MainWindowViewModel? first = null;
        MainWindowViewModel? reopened = null;
        Window? window = null;
        try
        {
            var marker = Path.Combine(root.FullName, "ssh-attempts");
            var shim = Path.Combine(root.CreateSubdirectory("shim").FullName, "ssh");
            File.WriteAllText(shim, "#!/bin/sh\nprintf '%s\\000' \"$*\" >> \"$LIBERCODE_PIN_FIXTURE_SSH_MARKER\"\nexit 1\n");
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable("LIBERCODE_PIN_FIXTURE_SSH_MARKER", marker);
            Environment.SetEnvironmentVariable("PATH", Path.GetDirectoryName(shim));
            var calibrationStart = new ProcessStartInfo(shim) { UseShellExecute = false };
            calibrationStart.ArgumentList.Add("calibration");
            using (var calibration = Process.Start(calibrationStart)!)
                Require(calibration.WaitForExit(2000) && calibration.ExitCode == 1 &&
                    ReadSshAttempts().SequenceEqual(["calibration"]),
                    "the SSH shadow records an executable positive calibration without connecting");

            var db = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("providers.devices", """[{"host":"vps-fixture.invalid","label":"VPS"},{"host":"studio-fixture.invalid","label":"Studio"}]""");
            store.WriteSetting(setting, """["ssh:vps-fixture.invalid"]""");
            var localPath = root.CreateSubdirectory("local").FullName;
            var projects = new (string Id, string Name, string Path, string? Host, string Draft)[]
            {
                (localId, "This machine", localPath, null, localDraft),
                (vpsId, "VPS", "/workspace/fixture-vps", vpsHost, "VPS draft must stay separate"),
                (studioId, "Studio", "/workspace/fixture-studio", studioHost, "Studio draft must stay separate"),
                (studioBackupId, "Studio backup", "/workspace/fixture-studio-backup", studioHost, "Same-host backup has another draft"),
            };
            var providers = projects.Select(project => MakeProvider(project.Id, project.Host)).ToArray();
            var revisions = new Dictionary<string, string?>();
            var configurations = new Dictionary<string, string>();
            string localThreadId = "";
            for (var i = 0; i < projects.Length; i++)
            {
                var project = projects[i];
                var provider = providers[i];
                var model = new ModelSelection(provider.InstanceId, provider.Driver, provider.Models[0].Id, "");
                var configuration = new ProjectConfiguration { RemoteHost = project.Host, DefaultModel = model, Workspace = "local" };
                configurations[project.Id] = configuration.Serialize();
                store.WriteSetting("project.location:" + project.Id, project.Path);
                store.WriteSetting(ProjectConfiguration.SettingKey(project.Id), configurations[project.Id]);
                var thread = store.CreateThread(project.Id, project.Name, project.Name + " fixture", model);
                if (project.Id == localId) localThreadId = thread.ThreadId;
                revisions[project.Id] = store.WriteNewThreadDraft(project.Id, project.Draft, null);
            }

            var vm = first = CreateWorkspace(store);
            var flyout = new WorkspaceFlyout { DataContext = vm };
            window = new Window { Width = 1020, Height = 850, Content = flyout };
            window.Show();
            Pump(160);
            var firstStartup = AwaitStartupChecks(["calibration"]);
            var trigger = Trigger(flyout);
            Open(trigger);
            var firstLocal = Choice(localId);
            Require(firstLocal.IsEffectivelyVisible && vm.NewThreadProject?.Id == localId,
                "the selected local route and existing native selector are mounted");
            var pin = Pin(studioId) ??
                throw new InvalidOperationException("real open Run on dropdown exposes a separate Studio pin button");
            Order(vpsId, localId, studioId, studioBackupId);
            Require(Dividers() == 1, "the open dropdown separates pinned and other devices once");
            var siblingPin = Pin(studioBackupId);
            var initialY = Position(Choice(studioId)).Y;
            var siblingY = Position(Choice(studioBackupId)).Y;
            Require(pin.Content is "☆" && siblingPin?.Content is "☆", "both Studio routes begin unpinned");
            PointerClick(pin);
            Require(ReferenceEquals(Choice(localId), firstLocal) && Position(Choice(studioId)).Y == initialY &&
                    Position(Choice(studioBackupId)).Y == siblingY &&
                    ReferenceEquals(Pin(studioId), pin) && ReferenceEquals(Pin(studioBackupId), siblingPin) &&
                    pin.Content is "★" && siblingPin?.Content is "★" &&
                    vm.NewThreadProject?.Id == localId && vm.NewThreadPrompt == localDraft &&
                    Pins(store).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(["ssh:" + studioHost, "ssh:" + vpsHost]),
                "pointer pin writes only Studio pin without selecting, closing or moving the live list");
            Order(vpsId, localId, studioId, studioBackupId);

            Close(Choice(localId));
            Open(trigger);
            Order(studioId, studioBackupId, vpsId, localId);
            Require(Dividers() == 1 && Choice(localId).IsFocused, "reopen reorders pins and focuses the selected local route");
            Press(Choice(localId), Key.Up, PhysicalKey.ArrowUp);
            Require(Choice(vpsId).IsFocused, "native ArrowUp highlights VPS without selecting it");
            Press(Choice(vpsId), Key.P, PhysicalKey.P, RawInputModifiers.Alt | RawInputModifiers.Shift, "P");
            Require(Pins(store).SequenceEqual(["ssh:" + studioHost]) && vm.NewThreadProject?.Id == localId &&
                vm.NewThreadPrompt == localDraft, "native Alt+Shift+P unpins the exact highlighted VPS, never selects the device");
            Order(studioId, studioBackupId, vpsId, localId);

            Close(Choice(vpsId));
            Open(trigger);
            Order(studioId, studioBackupId, localId, vpsId);
            Require(Dividers() == 1, "a fresh popup demotes only VPS below the local route");
            // Another handle edits a distinct host while this popup retains its prior row and glyph snapshot.
            using (var peer = SqliteOrchestrationEngine.OpenCurrentSchema(db))
                peer.WriteSetting(setting, """["ssh:studio-fixture.invalid","ssh:vps-fixture.invalid"]""");
            Require(Pin(vpsId)?.Content is "☆", "the open popup retains the prior VPS glyph after a peer write");
            PointerClick(Pin(studioBackupId)!);
            Require(Pins(store).SequenceEqual(["ssh:" + vpsHost]) && Pin(studioId)?.Content is "☆" &&
                    Pin(studioBackupId)?.Content is "☆" && vm.NewThreadProject?.Id == localId,
                "same-host unpin merges with the latest persisted distinct VPS pin instead of overwriting it from the open snapshot");
            Order(studioId, studioBackupId, localId, vpsId);
            Close(Choice(localId));
            window.Close();
            window = null;

            Require(ReadSshAttempts().SequenceEqual(firstStartup),
                "no additional SSH command was launched throughout the first visible dropdown and actual pointer/keyboard pin actions");
            using var freshStore = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            var fresh = reopened = CreateWorkspace(freshStore);
            var freshFlyout = new WorkspaceFlyout { DataContext = fresh };
            window = new Window { Width = 1020, Height = 850, Content = freshFlyout };
            window.Show();
            Pump(120);
            var freshStartup = AwaitStartupChecks(firstStartup);
            Open(Trigger(freshFlyout));
            Order(vpsId, localId, studioId, studioBackupId);
            Require(Pins(freshStore).SequenceEqual(["ssh:" + vpsHost]) &&
                fresh.ActiveThread?.ThreadId == localThreadId && fresh.NewThreadProject?.Id == localId &&
                fresh.NewThreadProvider?.InstanceId == providers[0].InstanceId && fresh.NewThreadPrompt == localDraft &&
                freshStore.ListThreads().Count == 4 && freshStore.ListThreads().All(thread => thread.Turns.Count == 0) &&
                projects.All(project => freshStore.ReadSetting("project.location:" + project.Id) == project.Path &&
                    freshStore.ReadSetting(ProjectConfiguration.SettingKey(project.Id)) == configurations[project.Id] &&
                    freshStore.ReadNewThreadDraft(project.Id) is { } draft && draft.Body == project.Draft &&
                    draft.Revision == revisions[project.Id]) && ReadSshAttempts().SequenceEqual(freshStartup),
                "independent VM reloads only the exact pin; no checkout, provider, draft, thread, or SSH changes occur");
            Console.WriteLine("Native Run on pin: stable open list, exact keyboard unpin, persisted order, no routing effects.");

            string[] ReadSshAttempts() => File.ReadAllText(marker).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            string[] AwaitStartupChecks(string[] previous)
            {
                // The three registered remote projects each request an entry stat.
                // Initial Settings also reads the most recent project's t3.json
                // and canonical directory. All five hit the fail-fast shim.
                var expected = projects.Where(project => project.Host is not null).ToArray();
                var settingsProject = projects[^1];
                var expectedCount = expected.Length + 2;
                var deadline = Stopwatch.StartNew();
                var all = ReadSshAttempts();
                while (all.Length < previous.Length + expectedCount && deadline.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Pump(15);
                    all = ReadSshAttempts();
                }
                var startup = all.Skip(previous.Length).ToArray();
                var expectedSettingsReads = startup.Count(command => IsPathOnHost(command, settingsProject.Host, settingsProject.Path + "/t3.json") &&
                        command.Contains("head -c", StringComparison.Ordinal)) == 1 &&
                    startup.Count(command => IsPathOnHost(command, settingsProject.Host, settingsProject.Path) &&
                        command.Contains("pwd -P", StringComparison.Ordinal)) == 1;
                Require(all.Take(previous.Length).SequenceEqual(previous) && startup.Length == expectedCount &&
                    expectedSettingsReads &&
                    expected.All(project => startup.Count(command => IsPathOnHost(command, project.Host, project.Path) &&
                        command.Contains("readlink", StringComparison.Ordinal) &&
                        command.Contains("elif [ -d", StringComparison.Ordinal)) == 1),
                    "only the exact three checkout stats and two Settings reads may precede the pin gesture; got " +
                        string.Join("; ", startup));
                static bool IsPathOnHost(string command, string? host, string path) =>
                    command.Contains("-- " + host + " ", StringComparison.Ordinal) &&
                    command.Contains(path + "'", StringComparison.Ordinal);
                return all;
            }

            MainWindowViewModel CreateWorkspace(SqliteOrchestrationEngine sqlite)
            {
                var workspace = new MainWindowViewModel(sqlite);
                workspace.Settings.InitializeProviderDevices([new(vpsHost, "VPS"), new(studioHost, "Studio")]);
                typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, providers);
                workspace.ActiveThread = sqlite.GetThread(localThreadId);
                workspace.OpenNewThreadCommand.Execute(null);
                return workspace;
            }

            static Button Trigger(WorkspaceFlyout view) => view.GetVisualDescendants().OfType<Button>()
                .Single(button => button.Name == "NewThreadExecutionEnvironmentButton" && button.IsEffectivelyVisible);
            void Open(Button selector)
            {
                Click(window!, selector);
                Require(ShownChoices().Length == 4, "Run on opens four genuine native choices across three hosts");
            }
            void Close(Button focused)
            {
                Press(focused, Key.Escape, PhysicalKey.Escape);
                Require(ShownChoices().Length == 0, "native Escape closes Run on without choosing a device");
            }
            Control[] PopupRoots() => window!.OpenedPopups.Select(popup => popup.Child).OfType<Control>().ToArray();
            Button[] ShownChoices() => PopupRoots().SelectMany(popup => popup.GetVisualDescendants().OfType<Button>())
                .Where(button => button.Name == "NewThreadExecutionEnvironmentChoice" && button.IsEffectivelyVisible).ToArray();
            Button Choice(string id) => ShownChoices().Single(button => Id(button) == id);
            Button? Pin(string id) => PopupRoots().SelectMany(popup => popup.GetVisualDescendants().OfType<Button>())
                .SingleOrDefault(button => button.Name == "NewThreadExecutionEnvironmentPin" && button.IsEffectivelyVisible && Id(button) == id);
            int Dividers() => PopupRoots().SelectMany(popup => popup.GetVisualDescendants().OfType<Separator>()).Count(separator =>
                separator.Name == "NewThreadExecutionEnvironmentPinDivider" && separator.IsEffectivelyVisible);
            static string? Id(Button button) => (button.DataContext as NewThreadExecutionEnvironmentChoice)?.Project.Id;
            static Point Position(Button button) => button.TranslatePoint(default, TopLevel.GetTopLevel(button)!)!.Value;
            void Order(params string[] order)
            {
                var actual = ShownChoices().OrderBy(button => Position(button).Y).Select(Id).ToArray();
                Require(actual.SequenceEqual(order), "visible route order: " + string.Join(", ", actual));
            }
            string[] Pins(SqliteOrchestrationEngine sqlite) =>
                JsonSerializer.Deserialize<string[]>(sqlite.ReadSetting(setting) ?? "[]") ?? [];
            void Press(Button target, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None, string? symbol = null)
            {
                var top = TopLevel.GetTopLevel(target)!;
                top.KeyPress(key, mods, physical, symbol);
                var release = key == Key.Escape ? window! : top;
                release.KeyRelease(key, mods, physical, symbol);
                Pump(160);
            }
            static void PointerClick(Button target)
            {
                var top = TopLevel.GetTopLevel(target)!;
                var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), top)!.Value;
                var hit = top.InputHitTest(point) as Visual;
                Require(hit is not null && (hit == target || target.IsVisualAncestorOf(hit)), "pointer lands on the actual pin control");
                top.MouseMove(point);
                top.MouseDown(point, MouseButton.Left);
                top.MouseUp(point, MouseButton.Left);
                Pump(155);
            }
        }
        finally
        {
            window?.Close();
            var close = typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!;
            if (reopened is not null) close.Invoke(reopened, []);
            if (first is not null) close.Invoke(first, []);
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Environment.SetEnvironmentVariable("LIBERCODE_PIN_FIXTURE_SSH_MARKER", oldMarker);
            root.Delete(recursive: true);
        }

        static ProviderInstanceInfo MakeProvider(string id, string? host) =>
            new("provider-" + id, ProviderDriverKind.Codex, id, "", true, true,
                [new("fixture-model", "Fixture model", ProviderDriverKind.Codex, [], "")],
                new ProviderConfiguration(BinaryPath: "/bin/false", RemoteHost: host ?? string.Empty));
    }
}
