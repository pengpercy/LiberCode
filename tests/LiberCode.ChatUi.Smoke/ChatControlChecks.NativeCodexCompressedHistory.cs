using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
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
    internal static void NativeCodexCompressedHistory()
    {
        // Frozen AgentSessionScanner.test.ts:926; only disposable local roots
        // are configured. Neither provider binary nor a real history is used.
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string compressedId = "019a5f00-0000-7000-8000-00000000000c";
        const string plainId = "019a5f00-0000-7000-8000-00000000000d";
        const string prompt = "Compressed prompt", answer = "Compressed answer";
        var now = new DateTimeOffset(2026, 8, 24, 12, 0, 0, TimeSpan.Zero);
        var fixture = Directory.CreateTempSubdirectory("libercode-compressed-codex-fixture-");
        var oldHome = Environment.GetEnvironmentVariable("HOME");
        var oldTemp = Environment.GetEnvironmentVariable("TMPDIR");
        MainWindowViewModel? workspace = null;
        Window? window = null;
        try
        {
            var home = fixture.CreateSubdirectory("home");
            var temp = home.CreateSubdirectory("temporary");
            Environment.SetEnvironmentVariable("HOME", home.FullName);
            Environment.SetEnvironmentVariable("TMPDIR", temp.FullName);
            Require(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) == home.FullName &&
                Path.TrimEndingDirectorySeparator(Path.GetTempPath()) == temp.FullName,
                "fixture process owns isolated home and temporary roots");
            var providerHome = fixture.CreateSubdirectory("codex");
            var sessions = providerHome.CreateSubdirectory("sessions");
            var bucket = sessions.CreateSubdirectory("2026/08/20");
            var compressedProject = fixture.CreateSubdirectory("compressed-workspace");
            var plainProject = fixture.CreateSubdirectory("plain-workspace");
            var refusedProject = fixture.CreateSubdirectory("refused-workspace");
            var outside = fixture.CreateSubdirectory("outside");
            var source = new ProviderInstanceInfo("fixture-compressed-codex", ProviderDriverKind.Codex, "Fixture Codex",
                "", false, false, [], new ProviderConfiguration(BinaryPath: Path.Combine(providerHome.FullName, "not-a-provider"),
                    HomePath: providerHome.FullName));
            string BaseName(string day, string id) => $"rollout-2026-08-{day}T10-00-00-{id}.jsonl";
            string SourceText(string id, DirectoryInfo project, string user, string reply) => string.Join('\n', [
                JsonSerializer.Serialize(new { type = "session_meta", payload = new { id, cwd = project.FullName } }),
                JsonSerializer.Serialize(new { type = "event_msg", timestamp = "2026-08-20T10:00:00.000Z",
                    payload = new { type = "user_message", message = user } }),
                JsonSerializer.Serialize(new { type = "response_item", timestamp = "2026-08-20T10:01:00.000Z",
                    payload = new { type = "message", role = "assistant", content = new[] { new { type = "output_text", text = reply } } } })
            ]);
            string Name(string id) => Path.Combine(bucket.FullName, BaseName("20", id) + ".zst");
            var plainText = SourceText(plainId, plainProject, "Plain authoritative prompt", "Plain authoritative answer");
            var plainFile = Path.Combine(bucket.FullName, BaseName("20", plainId));
            File.WriteAllText(plainFile, plainText);
            var compressedText = SourceText(compressedId, compressedProject, prompt, answer);
            var compressedFile = Name(compressedId);
            var compressedBytes = CompressCodexFixture(Encoding.UTF8.GetBytes(compressedText));
            File.WriteAllBytes(compressedFile, compressedBytes);
            File.SetLastWriteTimeUtc(compressedFile, now.AddDays(-4).UtcDateTime);
            // The empty-HomePath negative must confront the exact same
            // valid compressed record at the default synthetic HOME root.
            // A missing default directory/file would make refusal vacuous.
            var defaultBucket = home.CreateSubdirectory(".codex/sessions/2026/08/20");
            var defaultCompressed = Path.Combine(defaultBucket.FullName, BaseName("20", compressedId) + ".zst");
            var defaultPlain = Path.Combine(defaultBucket.FullName, BaseName("20", plainId));
            File.WriteAllBytes(defaultCompressed, compressedBytes);
            File.WriteAllText(defaultPlain, plainText);
            Require(File.ReadAllBytes(defaultCompressed).SequenceEqual(compressedBytes) &&
                File.ReadAllText(defaultPlain) == plainText && defaultCompressed != compressedFile &&
                !File.Exists(defaultCompressed[..^4]), "the owned default synthetic root contains the same valid compressed-only frame and ordinary plain control");
            File.WriteAllBytes(Name(plainId), CompressCodexFixture(Encoding.UTF8.GetBytes(
                SourceText(plainId, refusedProject, "Compressed must not supersede plain", "No authority"))));
            // Distinct date bucket, no adjacent plain file. The global
            // discovered-plain-ID rule (not just named counterpart metadata)
            // must keep this copy from manufacturing a conflicting project.
            var duplicateBucket = sessions.CreateSubdirectory("2026/08/19");
            var differentDateDuplicate = Path.Combine(duplicateBucket.FullName, BaseName("19", plainId) + ".zst");
            var differentDateBytes = CompressCodexFixture(Encoding.UTF8.GetBytes(
                SourceText(plainId, refusedProject, "Different bucket must not supersede plain", "No authority")));
            File.WriteAllBytes(differentDateDuplicate, differentDateBytes);
            Require(!File.Exists(differentDateDuplicate[..^4]), "different-date duplicate really lacks an adjacent plain file");

            // Each otherwise valid forbidden transcript has its own canonical
            // filename and parsed native ID. These would create a third actual
            // project row if the new reader silently followed the boundary.
            string BadId(int n) => $"019a5f00-0000-7000-8000-{n:x12}";
            byte[] InvalidBody(int n) => CompressCodexFixture(Encoding.UTF8.GetBytes(
                SourceText(BadId(n), refusedProject, $"Forbidden {n}", "Never import")));
            var badRelative = new Dictionary<string, string>();
            void RecordBad(int n, string full) => badRelative.Add(BadId(n),
                Path.GetRelativePath(sessions.FullName, full).Replace(Path.DirectorySeparatorChar, '/'));
            var corrupt = Name(BadId(101));
            File.WriteAllBytes(corrupt, InvalidBody(101)[..^1]); RecordBad(101, corrupt);
            var trailing = Name(BadId(102));
            File.WriteAllBytes(trailing, [.. InvalidBody(102), 0x41]); RecordBad(102, trailing);
            var concatenated = Name(BadId(103));
            File.WriteAllBytes(concatenated, [.. InvalidBody(103), .. InvalidBody(103)]); RecordBad(103, concatenated);
            var mismatched = Name(BadId(104));
            File.WriteAllBytes(mismatched, InvalidBody(105)); RecordBad(104, mismatched);
            var symlink = Name(BadId(106));
            var symlinkOutside = Path.Combine(outside.FullName, "external-symlink.zst");
            var symlinkBytes = InvalidBody(106);
            File.WriteAllBytes(symlinkOutside, symlinkBytes); File.CreateSymbolicLink(symlink, symlinkOutside); RecordBad(106, symlink);
            var hardlink = Name(BadId(107));
            var hardlinkOutside = Path.Combine(outside.FullName, "external-hardlink.zst");
            var hardlinkBytes = InvalidBody(107);
            File.WriteAllBytes(hardlinkOutside, hardlinkBytes);
            Require(CodexFixtureLink(hardlinkOutside, hardlink) == 0, "real outside hardlink fixture");
            RecordBad(107, hardlink);
            var fifo = Name(BadId(108));
            Require(CodexFixtureMkfifo(fifo, 0x180) == 0, "real never-opened FIFO with canonical rollout name");
            RecordBad(108, fifo);
            var oversized = Name(BadId(109));
            var oversizedBody = Encoding.UTF8.GetBytes(SourceText(BadId(109), refusedProject, "Forbidden oversized", "Never import") +
                "\n" + new string('x', 16 * 1024 * 1024));
            File.WriteAllBytes(oversized, CompressCodexFixture(oversizedBody)); RecordBad(109, oversized);
            var unknown = Name(BadId(110));
            var unknownBytes = CompressCodexFixture(Encoding.UTF8.GetBytes(
                SourceText(BadId(110), refusedProject, "Unknown frame size", "Never import")), unknownSize: true);
            Require(CodexFixtureFrameSize(unknownBytes, (nuint)unknownBytes.Length) == ulong.MaxValue,
                "the synthetic negative really has unknown frame content size");
            File.WriteAllBytes(unknown, unknownBytes);
            RecordBad(110, unknown);
            var externalDay = outside.CreateSubdirectory("day");
            var externalDayName = BaseName("21", BadId(111)) + ".zst";
            var externalDayFile = Path.Combine(externalDay.FullName, externalDayName);
            var externalDayBytes = InvalidBody(111);
            File.WriteAllBytes(externalDayFile, externalDayBytes);
            var dayAlias = Path.Combine(sessions.FullName, "2026/08/21");
            Directory.CreateSymbolicLink(dayAlias, externalDay.FullName);
            badRelative.Add(BadId(111), "2026/08/21/" + externalDayName);
            var homeAlias = Path.Combine(fixture.FullName, "provider-home-alias");
            Directory.CreateSymbolicLink(homeAlias, providerHome.FullName);

            var database = Path.Combine(fixture.FullName, "desktop.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:compressed-codex-inbox", fixture.FullName);
            var inbox = store.CreateThread("compressed-codex-inbox", "Fixture", "Inbox", Selection);
            var vm = workspace = new MainWindowViewModel(store) { ActiveThread = inbox };
            var settings = vm.Settings;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(settings, null);
            typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new[] { source });
            var view = new ProjectSettingsView { DataContext = settings };
            var hostWindow = window = new Window { Width = 1000, Height = 840, Content = new ScrollViewer { Content = view } };
            hostWindow.Show(); hostWindow.Activate(); Pump(150);
            Press(ButtonFor(settings.OpenProjectImportCommand));
            Require(settings.IsProjectImportOpen && settings.ProjectImportDevice is { Host.Length: 0 },
                "actual selected import device is local");
            Press(ButtonFor(settings.ScanImportProjectsCommand));
            WaitFor(() => !settings.IsProjectImportBusy && settings.ImportProjectChoices.Count > 0 &&
                Rows().Length == settings.ImportProjectChoices.Count, "real project import picker shows mounted results");
            var plain = settings.ImportProjectChoices.Single(choice => choice.Location == plainProject.FullName);
            Require(plain.Sessions is [{ Id: plainId, Title: "Plain authoritative prompt" }] &&
                plain.Sessions[0].File.EndsWith(".jsonl", StringComparison.Ordinal) &&
                Rows().Any(row => ReferenceEquals(row.DataContext, plain)) &&
                File.ReadAllText(plainFile) == plainText && File.ReadAllBytes(compressedFile).SequenceEqual(compressedBytes) &&
                store.GetThread(inbox.ThreadId)?.Turns.Count == 0 && store.ListThreads().Count == 1,
                "preflight actual ordinary plain Codex session in real picker with synthetic compressed frame present and database unchanged");
            var setup = (ProviderSetup)typeof(MainWindowViewModel).GetField("_providerSetup", hidden)!.GetValue(vm)!;
            var plainHistory = Task.Run(() => setup.ReadNativeSessionAsync(plain.Sessions[0], CancellationToken.None)).GetAwaiter().GetResult();
            Require(plainHistory.Candidate.File == "2026/08/20/" + BaseName("20", plainId) &&
                plainHistory.Candidate.Id == plainId && plainHistory.Candidate.Folder == plainProject.FullName &&
                plainHistory.Messages is [{ Role: "user", Content: "Plain authoritative prompt" },
                    { Role: "assistant", Content: "Plain authoritative answer" }] &&
                File.ReadAllBytes(differentDateDuplicate).SequenceEqual(differentDateBytes) &&
                store.GetThread(inbox.ThreadId)?.Turns.Count == 0,
                "existing direct plain reader returns exact original cached prompt/answer despite two synthetic compressed copies");
            Console.WriteLine("native compressed Codex preflight: actual local plain history mounted, frozen compressed-only frame present in configured synthetic sessions root, no import or provider run");
            if (settings.ImportProjectChoices.Count == 1 && settings.ImportProjectChoices.All(choice => choice.Location == plainProject.FullName))
                Console.WriteLine("native compressed Codex old outcome: valid compressed-only workspace absent from actual local import picker");
            Require(settings.ImportProjectChoices.Count == 2 &&
                settings.ImportProjectChoices.Any(choice => choice.Location == compressedProject.FullName),
                "native compressed Codex red: the valid compressed-only local workspace must be available in the real import picker");
            var choice = settings.ImportProjectChoices.Single(item => item.Location == compressedProject.FullName);
            Require(choice.Sessions is [{ Id: compressedId, Title: prompt }] &&
                choice.Sessions[0].File == "2026/08/20/" + BaseName("20", compressedId) + ".zst" &&
                choice.Sessions[0].SourceModifiedAt == now.AddDays(-4) &&
                choice.Sessions[0].UpdatedAt == DateTimeOffset.Parse("2026-08-20T10:01:00.000Z", System.Globalization.CultureInfo.InvariantCulture) &&
                settings.ImportProjectChoices.All(item => item.Location != refusedProject.FullName),
                "exact compressed source/date/ID/user prompt admitted; plain duplicate, corrupt, oversized, unknown, alias and nonregular files excluded");

            // Refuse direct selected-read attempts, not only discovery. These
            // are synthetic candidates with exact configured temporary roots.
            foreach (var (id, relative) in badRelative)
                Refused(new(source, relative, id, refusedProject.FullName, "Forbidden", now));
            Refused(choice.Sessions[0] with { File = "../" + choice.Sessions[0].File });
            Refused(choice.Sessions[0] with { Provider = source with { Configuration = source.Configuration! with { HomePath = homeAlias } } });
            // ProviderSetup caches UserHome. Verify that exact production
            // owner before invoking any default-root lookup; a different
            // cached home is a fixture failure, never a fallback data read.
            Require(typeof(ProviderSetup).GetField("UserHome", BindingFlags.Static | BindingFlags.NonPublic)!
                .GetValue(null) as string == home.FullName,
                "actual default-home resolver is bound to the owned synthetic HOME");
            var defaultSource = source with { Configuration = source.Configuration! with { HomePath = "" } };
            var defaultCandidates = Task.Run(() => setup.ScanNativeSessionsAsync(defaultSource, CancellationToken.None)).GetAwaiter().GetResult();
            Require(defaultCandidates is [{ Id: plainId }] &&
                defaultCandidates[0].Folder == plainProject.FullName &&
                defaultCandidates[0].File == "2026/08/20/" + BaseName("20", plainId),
                "actual default-root discovery reads the ordinary synthetic plain control, not the valid compressed-only frame");
            var defaultHistory = Task.Run(() => setup.ReadNativeSessionAsync(defaultCandidates[0], CancellationToken.None)).GetAwaiter().GetResult();
            Require(defaultHistory.Messages is [{ Role: "user", Content: "Plain authoritative prompt" },
                { Role: "assistant", Content: "Plain authoritative answer" }],
                "the same actual default-root plain reader returns its unchanged exact two messages");
            Refused(choice.Sessions[0] with { Provider = defaultSource });
            Require(File.ReadAllBytes(defaultCompressed).SequenceEqual(compressedBytes) &&
                File.ReadAllText(defaultPlain) == plainText && store.ListThreads().Count == 1,
                "default discovery/selected refusal did not modify or import either synthetic file");
            Console.WriteLine("native compressed Codex default boundary: same valid frame present, actual default plain discovery/read controls, compressed discovery and selected read refused.");
            Refused(choice.Sessions[0] with { Provider = source with { Configuration = source.Configuration! with { HomePath = providerHome.FullName + "\0invalid" } } });
            var selected = choice.Sessions[0];
            // A plain counterpart appearing after the picker scan must win
            // without silently redirecting this selected compressed record.
            var appearedPlain = compressedFile[..^4];
            File.WriteAllText(appearedPlain, SourceText(compressedId, plainProject, "New plain counterpart", "Do not import compressed"));
            Refused(selected);
            File.Delete(appearedPlain);

            // The corresponding plain alias is not absence and must never
            // silently produce a new data read or redirect this receipt.
            // A real picker rescan must not offer the alias's target folder,
            // the compressed workspace, or either duplicate copy.
            var plainAliasOutside = Path.Combine(outside.FullName, "plain-alias-payload.jsonl");
            var aliasText = SourceText(compressedId, refusedProject, "Forbidden alias prompt", "Forbidden alias reply");
            File.WriteAllText(plainAliasOutside, aliasText);
            File.CreateSymbolicLink(appearedPlain, plainAliasOutside);
            Refused(selected);
            Press(ButtonFor(settings.ScanImportProjectsCommand));
            WaitFor(() => !settings.IsProjectImportBusy && settings.ImportProjectChoices.Count > 0 &&
                Rows().Length == settings.ImportProjectChoices.Count, "actual picker rescan while matching plain symlink exists");
            Require(settings.ImportProjectChoices is [{ } plainWhileAlias] && plainWhileAlias.Location == plainProject.FullName &&
                plainWhileAlias.Sessions is [{ Id: plainId, Title: "Plain authoritative prompt" }] &&
                Rows().Any(row => ReferenceEquals(row.DataContext, plainWhileAlias)) &&
                store.ListThreads().Count == 1 && File.ReadAllText(plainAliasOutside) == aliasText,
                "matching plain symlink blocks compressed route without introducing its target or a provider/import operation");
            File.Delete(appearedPlain);
            Press(ButtonFor(settings.ScanImportProjectsCommand));
            WaitFor(() => !settings.IsProjectImportBusy && settings.ImportProjectChoices.Count == 2 &&
                Rows().Length == 2, "fresh actual picker restores the original two projects after alias removal");
            plain = settings.ImportProjectChoices.Single(item => item.Location == plainProject.FullName);
            choice = settings.ImportProjectChoices.Single(item => item.Location == compressedProject.FullName);
            Require(plain.Sessions is [{ Id: plainId, Title: "Plain authoritative prompt" }] &&
                choice.Sessions is [{ Id: compressedId, Title: prompt }] &&
                !ReferenceEquals(selected, choice.Sessions[0]), "fresh scan owns exact renewed compressed receipt and ordinary plain source");
            selected = choice.Sessions[0];
            var history = Task.Run(() => setup.ReadNativeSessionAsync(selected, CancellationToken.None)).GetAwaiter().GetResult();
            Require(history.Candidate.Id == compressedId && history.Messages is [{ Role: "user", Content: prompt },
                { Role: "assistant", Content: answer }] && history.OmittedMessageCount == 0,
                "selected compressed snapshot retains the frozen exact two-message conversation");

            foreach (var row in Rows())
                if (row.DataContext is ImportedProjectChoice item && item.IsSelected != ReferenceEquals(item, choice))
                    Click(hostWindow, row);
            Require(choice.IsSelected && !plain.IsSelected && settings.IncludeProjectSessions,
                "physical picker check selects only compressed workspace with session import");
            Press(ButtonFor(settings.ImportSelectedProjectsCommand));
            WaitFor(() => !settings.IsProjectImportBusy && !choice.IsSelected, "actual import operation settled");
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var imported = observer.ListThreads().Single(thread => thread.ImportedConversation is not null);
            Require(observer.ListThreads().Count == 2 && observer.ReadProjectLocations().Count == 2 &&
                observer.ReadProjectLocations()[imported.ProjectId] == compressedProject.FullName &&
                imported.ImportedConversation is { InstanceId: "fixture-compressed-codex", SessionId: compressedId, Host.Length: 0 } receipt &&
                receipt.ConfiguredHome == providerHome.FullName && receipt.Folder == compressedProject.FullName &&
                imported.Turns is [{ UserMessage: prompt, AssistantMarkdown: answer, Execution.Started: false }] &&
                vm.ActiveThread?.ThreadId == inbox.ThreadId && observer.GetThread(inbox.ThreadId)!.Turns.Count == 0 &&
                observer.ReadComposerQueue().Count == 0 && File.ReadAllBytes(compressedFile).SequenceEqual(compressedBytes) &&
                File.ReadAllBytes(symlinkOutside).SequenceEqual(symlinkBytes) && File.ReadAllBytes(hardlinkOutside).SequenceEqual(hardlinkBytes) &&
                File.ReadAllBytes(externalDayFile).SequenceEqual(externalDayBytes) && File.ReadAllText(plainFile) == plainText &&
                File.ReadAllText(plainAliasOutside) == aliasText && File.ReadAllBytes(differentDateDuplicate).SequenceEqual(differentDateBytes),
                "actual independent SQLite import preserves exact compressed ID, two cached messages, original bytes and unrelated active inbox; no provider dispatch");
            Console.WriteLine("native compressed Codex accepted: frozen compressed-only local picker, exact imported prompt/answer and SQLite identity, plain precedence, bounded invalid frames and unsafe synthetic aliases refused");

            CheckBox[] Rows() => view.GetVisualDescendants().OfType<CheckBox>().Where(check =>
                check.IsEffectivelyVisible && check.DataContext is ImportedProjectChoice).ToArray();
            Button ButtonFor(ICommand command) => view.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && ReferenceEquals(button.Command, command));
            void Press(Button button)
            {
                button.BringIntoView();
                WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0 &&
                    hostWindow.InputHitTest(Center(button, hostWindow)) is Visual hit &&
                    (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit)), "actual import button owns its mounted pointer target");
                Click(hostWindow, button);
            }
            void Refused(NativeSessionCandidate candidate)
            {
                try
                {
                    Task.Run(() => setup.ReadNativeSessionAsync(candidate, CancellationToken.None)).GetAwaiter().GetResult();
                    throw new InvalidOperationException("Unsafe synthetic compressed candidate unexpectedly admitted.");
                }
                catch (IOException) { }
            }
        }
        finally
        {
            window?.Close();
            if (workspace is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            Environment.SetEnvironmentVariable("HOME", oldHome);
            Environment.SetEnvironmentVariable("TMPDIR", oldTemp);
            fixture.Delete(recursive: true);
        }
    }

    private static byte[] CompressCodexFixture(byte[] bytes, bool unknownSize = false)
    {
        var capacity = CodexFixtureCompressBound((nuint)bytes.Length);
        Require(CodexFixtureZstdError(capacity) == 0 && capacity <= int.MaxValue, "synthetic libzstd compression bound");
        var buffer = new byte[(int)capacity];
        nuint actual;
        if (!unknownSize)
            actual = CodexFixtureCompress(buffer, capacity, bytes, (nuint)bytes.Length, 1);
        else
        {
            var context = CodexFixtureCreateContext();
            Require(context != IntPtr.Zero, "synthetic zstd compression context");
            try
            {
                Require(CodexFixtureZstdError(CodexFixtureSetParameter(context, 200, 0)) == 0,
                    "disable known-size field in negative synthetic frame");
                actual = CodexFixtureCompress2(context, buffer, capacity, bytes, (nuint)bytes.Length);
            }
            finally { CodexFixtureFreeContext(context); }
        }
        Require(CodexFixtureZstdError(actual) == 0 && actual <= capacity, "synthetic zstd frame compressed");
        return buffer[..(int)actual];
    }

    [DllImport("libzstd.so.1", EntryPoint = "ZSTD_getFrameContentSize")]
    private static extern ulong CodexFixtureFrameSize(byte[] input, nuint size);
    [DllImport("libzstd.so.1", EntryPoint = "ZSTD_compressBound")]
    private static extern nuint CodexFixtureCompressBound(nuint size);
    [DllImport("libzstd.so.1", EntryPoint = "ZSTD_compress")]
    private static extern nuint CodexFixtureCompress([Out] byte[] output, nuint capacity, byte[] input, nuint size, int level);
    [DllImport("libzstd.so.1", EntryPoint = "ZSTD_createCCtx")]
    private static extern IntPtr CodexFixtureCreateContext();
    [DllImport("libzstd.so.1", EntryPoint = "ZSTD_CCtx_setParameter")]
    private static extern nuint CodexFixtureSetParameter(IntPtr context, int param, int value);
    [DllImport("libzstd.so.1", EntryPoint = "ZSTD_compress2")]
    private static extern nuint CodexFixtureCompress2(IntPtr context, [Out] byte[] output, nuint capacity, byte[] input, nuint size);
    [DllImport("libzstd.so.1", EntryPoint = "ZSTD_freeCCtx")]
    private static extern nuint CodexFixtureFreeContext(IntPtr context);
    [DllImport("libzstd.so.1", EntryPoint = "ZSTD_isError")]
    private static extern uint CodexFixtureZstdError(nuint result);
    [DllImport("libc", EntryPoint = "link")]
    private static extern int CodexFixtureLink([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string target);
    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int CodexFixtureMkfifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
}
