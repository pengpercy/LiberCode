using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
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
    // Frozen AgentSessionScanner.test.ts:1757–1797. No actual provider process or remote source.
    internal static void NativeClaudeLongHistoryImport()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var fixture = Directory.CreateTempSubdirectory("native-claude-long-history-import-");
        try
        {
            var home = fixture.CreateSubdirectory("claude").FullName;
            var good = fixture.CreateSubdirectory("workspace").FullName;
            const string shortId = "session-200";
            const string longId = "session-201";
            Write(shortId, 200);
            var fixtureLong = Write(longId, 201);
            var db = Path.Combine(fixture.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:inbox", fixture.FullName);
            var inbox = store.CreateThread("inbox", "Fixture", "Inbox", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = inbox };
            var settings = vm.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            var provider = new ProviderInstanceInfo("fixture", ProviderDriverKind.Claude, "Claude", "", false, false, [],
                new ProviderConfiguration(BinaryPath: Path.Combine(home, "unused-provider"), HomePath: home));
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { provider });
            var view = new ProjectSettingsView { DataContext = settings };
            var window = new Window { Width = 980, Height = 820, Content = new ScrollViewer { Content = view } };
            window.Show();
            try
            {
                Pump(150);
                Press(ButtonFor(settings.OpenProjectImportCommand));
                var device = settings.ProjectImportDevice;
                Require(settings.IsProjectImportOpen && device is { Host.Length: 0 } && Directory.Exists(good),
                    "the real import picker and fixture working directory are owned locally");
                Press(ButtonFor(settings.ScanImportProjectsCommand));
                WaitFor(() => !settings.IsProjectImportBusy && Choices().Length == 1 &&
                    Choices().Length == settings.ImportProjectChoices.Count, "the local workspace is physically listed");
                var box = Choices().Single();
                var found = (ImportedProjectChoice)box.DataContext!;
                Require(ReferenceEquals(device, settings.ProjectImportDevice) && found.Location == good &&
                    found.Sessions.Count == 2 && found.Sessions.Any(row => row.Id == shortId && row.Title == "Message 0") &&
                    found.Sessions.Any(row => row.Id == longId && row.Title == "Message 0") &&
                    store.ReadProjectLocations().Count == 1 && vm.ActiveThread?.ThreadId == inbox.ThreadId,
                    "both exact fixture transcripts are discovered through the mounted local import control");
                static IEnumerable<(string, string)> Expected(int start, int count) =>
                    Enumerable.Range(start, count).Select(i => (i == 0 ? "user" : "assistant", $"Message {i}"));
                static IEnumerable<(string, string)> Visible(NativeSessionHistory history) =>
                    history.Messages.Select(item => (item.Role, item.Content));
                var scanner = new ProviderSetup(fixture.FullName);
                var mountedLong = found.Sessions.Single(row => row.Id == longId);
                var (shortHistory, rawLong, longHistory, exactPublicRefusal) = Task.Run(async () =>
                {
                    var scanned = await scanner.ScanNativeSessionsAsync(provider, CancellationToken.None);
                    Require(scanned.Count == 2, "the real local scanner has both native source receipts");
                    var shortParsed = await scanner.ReadNativeSessionAsync(scanned.Single(row => row.Id == shortId), CancellationToken.None);
                    Require(Visible(shortParsed).SequenceEqual(Expected(0, 200)),
                        "the actual 200-message source excludes every nonconversation sentinel without spending a message slot");

                    var candidate = scanned.Single(row => row.Id == longId);
                    var relative = Path.GetRelativePath(Path.Combine(home, "projects"), fixtureLong.Path)
                        .Replace(Path.DirectorySeparatorChar, '/');
                    Require(candidate.File == relative && mountedLong.File == relative && candidate.Folder == good &&
                        mountedLong.Folder == good && candidate.SourceModifiedAt == mountedLong.SourceModifiedAt &&
                        candidate.SourceModifiedAt == new DateTimeOffset(File.GetLastWriteTimeUtc(fixtureLong.Path)) &&
                        candidate.Provider.InstanceId == provider.InstanceId && mountedLong.Provider.InstanceId == provider.InstanceId,
                        "the actual mounted and independent scanner receipts resolve to the same known unchanged local fixture");
                    var original = await File.ReadAllTextAsync(fixtureLong.Path);
                    Require(original == fixtureLong.Data, "the long fixture has the exact original JSONL bytes before public replay");
                    var raw = ProviderSetup.ParseNativeHistory(provider, candidate.File, original, candidate.SourceModifiedAt)
                        ?? throw new InvalidOperationException("The public parser did not return the exact long transcript.");
                    Require(raw.Candidate.Id == candidate.Id && raw.Candidate.Folder == candidate.Folder,
                        "the exact long raw projection still owns the scanned session ID and working folder");

                    try
                    {
                        var replayed = await scanner.ReadNativeSessionAsync(candidate, CancellationToken.None);
                        return (shortParsed, raw, (NativeSessionHistory?)replayed, false);
                    }
                    catch (IOException error) when (error.Message == "The selected transcript changed or contains no conversation." &&
                        Visible(raw).SequenceEqual(Expected(1, 200)))
                    {
                        return (shortParsed, raw, (NativeSessionHistory?)null, true);
                    }
                }).GetAwaiter().GetResult();
                Console.WriteLine("Native Claude history limit preflight: exact 200-message control and both real local receipts.");
                if (exactPublicRefusal && Visible(rawLong).SequenceEqual(Expected(1, 200)))
                {
                    Console.WriteLine("Native Claude history limit public read: the owned 201-message transcript refused after losing its user anchor.");
                    Console.WriteLine("Native Claude history limit old outcome: the 201-message source dropped its only real user request.");
                }
                var omitted = typeof(NativeSessionHistory).GetProperty("OmittedMessageCount");
                var expected = Expected(0, 1).Concat(Expected(2, 199)).ToArray();
                Require(longHistory is not null && Visible(longHistory).SequenceEqual(expected) &&
                    Visible(rawLong).SequenceEqual(expected) && (int?)omitted?.GetValue(rawLong) == 1 &&
                    (int?)omitted?.GetValue(shortHistory) == 0 && (int?)omitted?.GetValue(longHistory) == 1,
                    "Native Claude history limit red: retain the first real user message and 199 latest messages, omitting exactly one.");

                if (!found.IsSelected) Press(box);
                Require(found.IsSelected && settings.IncludeProjectSessions, "the owned workspace and both real histories will import");
                Press(ButtonFor(settings.ImportSelectedProjectsCommand));
                WaitFor(() => !settings.IsProjectImportBusy && !found.IsSelected, "the real local apply finishes");
                var beforeRepeat = store.ListThreads().Where(row => row.ImportedConversation is not null)
                    .ToDictionary(row => row.ThreadId, row => row.Turns.Single().TurnId, StringComparer.Ordinal);
                Require(beforeRepeat.Count == 2, "both histories were committed before retrying the same unchanged selection");
                Press(box);
                Require(found.IsSelected, "the same owned project can explicitly be imported again");
                Press(ButtonFor(settings.ImportSelectedProjectsCommand));
                WaitFor(() => !settings.IsProjectImportBusy && !found.IsSelected, "the repeated local apply finishes");
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var locations = reopened.ReadProjectLocations();
                var threads = reopened.ListThreads();
                var imports = threads.Where(row => row.ImportedConversation is not null)
                    .ToDictionary(row => row.ImportedConversation!.SessionId, StringComparer.Ordinal);
                var shorter = imports[shortId];
                var longer = imports[longId];
                var persisted = typeof(ThreadRecord).GetProperty("ImportedOmittedMessageCount");
                Require(ReferenceEquals(device, settings.ProjectImportDevice) && locations.Count == 2 &&
                    locations["inbox"] == fixture.FullName && threads.Count == 3 && imports.Count == 2 &&
                    imports.Values.All(thread => locations[thread.ProjectId] == good && thread.Title == "Message 0" &&
                        thread.ImportedConversation is { InstanceId: "fixture" } receipt &&
                        receipt.Folder == good && receipt.ConfiguredHome == home &&
                        thread.Turns is [{ UserMessage: "Message 0", Execution.Started: false }] &&
                        receipt.LastImportedTurn == thread.Turns[0].TurnId &&
                        beforeRepeat.TryGetValue(thread.ThreadId, out var original) && original == thread.Turns[0].TurnId) &&
                    shorter.Turns[0].AssistantMarkdown == string.Join("\n\n", Expected(1, 199).Select(x => x.Item2)) &&
                    longer.Turns[0].AssistantMarkdown == string.Join("\n\n", Expected(2, 199).Select(x => x.Item2)) &&
                    (int?)persisted?.GetValue(shorter) == 0 && (int?)persisted?.GetValue(longer) == 1 &&
                    vm.ActiveThread?.ThreadId == inbox.ThreadId && reopened.GetThread(inbox.ThreadId)!.Turns.Count == 0 &&
                    reopened.ReadComposerQueue().Count == 0,
                    "reopened SQLite preserves the exact owner, real first requests and retained replies, omissions, and inert resume receipts");

                var timeline = new MessagesTimeline { DataContext = vm };
                window.Content = timeline;
                vm.ActiveThread = longer;
                WaitFor(() => Notices().Length == 1, "the actual long conversation shows a single omission label");
                Require(Notices()[0].Text is "初次导入时省略了 1 条消息" or "Initial import omitted 1 messages.", "the mounted label reports exactly one omission");
                vm.ActiveThread = shorter;
                WaitFor(() => Notices().Length == 0, "the complete conversation does not report omissions");
                Console.WriteLine("Native Claude history limit: exact retained vectors and owned count survived SQLite reopen.");
                TextBlock[] Notices() => timeline.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.Name == "ImportedHistoryOmission" && text.IsEffectivelyVisible).ToArray();
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }

            (string Path, string Data) Write(string id, int count)
            {
                var group = Directory.CreateDirectory(Path.Combine(home, "projects", "-slug-" + id));
                var rows = Enumerable.Range(0, count).Select(i => JsonSerializer.Serialize(new
                {
                    type = i == 0 ? "user" : "assistant", cwd = good, sessionId = id, message = new { content = $"Message {i}" }
                })).ToList();
                rows.Add(JsonSerializer.Serialize(new { type = "user", isMeta = true, message = new { content = "Setup" } }));
                rows.Add(JsonSerializer.Serialize(new { type = "user", isCompactSummary = true, message = new { content = "Summary" } }));
                rows.Add(JsonSerializer.Serialize(new { type = "assistant", isSidechain = true, message = new { content = "Sidechain" } }));
                rows.Add(JsonSerializer.Serialize(new { type = "assistant", message = new { content = new[] { new { type = "tool_use" } } } }));
                rows.Add("malformed");
                var path = Path.Combine(group.FullName, "session.jsonl");
                var data = string.Join("\n", rows) + "\n";
                File.WriteAllText(path, data);
                return (path, data);
            }

            Button ButtonFor(ICommand command) => view.GetVisualDescendants().OfType<Button>()
                .Single(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));
            CheckBox[] Choices() => view.GetVisualDescendants().OfType<CheckBox>()
                .Where(check => check.IsEffectivelyVisible && check.DataContext is ImportedProjectChoice).ToArray();
            void Press(Button button)
            {
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 &&
                    window.InputHitTest(Center(button, window)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "actual owned import control has a physical hit point");
                Click(window, button);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
