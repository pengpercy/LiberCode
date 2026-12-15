using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeImageOnlyFirstMessageTitle()
    {
        // Frozen projectThreadStartTurn.test.ts:12, image case 782ded5dfc552fa7.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "fixture-image-start";
        const string expectedTitle = "Attached image";
        const string fileName = "photo.png";
        const string sentinel = "Existing unrelated draft";
        var root = Directory.CreateTempSubdirectory("image-only-first-title-");
        var uiText = typeof(MainWindow).Assembly.GetType("LiberCode.ViewModels.UiText", throwOnError: true)!;
        var language = uiText.GetProperty("LanguagePreference", BindingFlags.Static | BindingFlags.NonPublic)!;
        var originalLanguage = (string)language.GetValue(null)!;
        var setLanguage = uiText.GetMethod("SetLanguage")!;
        MainWindowViewModel? workspace = null;
        MainWindow? window = null;
        try
        {
            var storePath = Path.Combine(root.FullName, "fixture.db");
            var repo = root.CreateSubdirectory("checkout").FullName;
            using var store = new SqliteOrchestrationEngine(storePath);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("language", "English");
            var driver = new ImageOnlyTitleDriver();
            var selection = new ModelSelection("image-start-offline", driver.Kind, "fixture", "");
            store.WriteSetting("project.location:" + project, repo);
            store.WriteSetting(ProjectConfiguration.SettingKey(project), new ProjectConfiguration
            { Workspace = "local", DefaultModel = selection }.Serialize());
            var origin = store.CreateThread(project, "Fixture", "Existing", selection);
            store.WriteComposerDraft(origin.ThreadId, sentinel);
            using var pixels = new SKBitmap(7, 5);
            pixels.Erase(SKColors.BlueViolet);
            using var encoded = pixels.Encode(SKEncodedImageFormat.Png, 100) ??
                throw new InvalidOperationException("Cannot encode fixture image");
            var bytes = encoded.ToArray();
            var originalFile = Path.Combine(root.FullName, fileName);
            File.WriteAllBytes(originalFile, bytes);
            var attachment = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)),
                fileName, "image/png", bytes.Length);
            using (var png = File.OpenRead(originalFile))
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                Task.Run(() => store.QueuedFiles.SaveAsync(attachment, png, deadline.Token), deadline.Token).GetAwaiter().GetResult();
            var draftRevision = store.WriteProjectComposerDraft(project, "", null, [attachment]);
            Require(draftRevision is not null, "the owned project has an exact image-only SQLite draft");

            var attachmentRoot = Path.Combine(root.FullName, "sent-attachments");
            var vm = workspace = new MainWindowViewModel(store);
            typeof(MainWindowViewModel).GetProperty("ComposerAttachmentRootOverride", hidden)!.SetValue(vm, attachmentRoot);
            setLanguage.Invoke(null, ["English"]);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var type = typeof(MainWindowViewModel);
            var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(vm)!;
            var drivers = (Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                .GetField("_drivers", hidden)!.GetValue(router)!;
            drivers[driver.Kind] = driver;
            type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(vm, new ProviderInstanceInfo[]
            {
                new(selection.InstanceId, driver.Kind, "Offline fixture", "", true, true,
                    [new(selection.ModelId, "Fixture model", driver.Kind, [], "")],
                    new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: root.FullName))
            });
            vm.ActiveThread = origin;
            window = new MainWindow { Width = 1500, Height = 900, DataContext = vm };
            window.Show();
            window.Activate();
            Pump(240);
            var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
            var start = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && AutomationProperties.GetName(button) == "New conversation");
            Click(window, start);
            var composer = window.FindControl<Composer>("ChatComposer")!;
            var send = composer.FindControl<Button>("PrimarySendButton")!;
            var input = composer.FindControl<TextBox>("MessageInput")!;
            WaitFor(() => vm.IsProjectDraftOpen && vm.DraftProject?.Id == project &&
                    string.IsNullOrEmpty(input.Text) && send.IsEffectivelyVisible && send.IsEffectivelyEnabled &&
                    composer.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                        button.DataContext is ComposerAttachment { Name: fileName } && AutomationProperties.GetName(button) == fileName),
                "the real centered new-conversation draft displays one verified PNG with no authored text and an enabled Send");
            Require(store.ListThreads().Count == 1 && store.GetThread(origin.ThreadId)!.Turns.Count == 0 &&
                    driver.Calls == 0 && vm.ComposerText.Length == 0,
                "the existing draft selection itself neither allocates a new thread nor dispatches");
            Click(window, send);
            WaitFor(() => driver.Seen.Task.IsCompletedSuccessfully && vm.ActiveThread?.ThreadId != origin.ThreadId &&
                    store.ListThreads().Any(thread => thread.ThreadId != origin.ThreadId && thread.Turns.Count == 1),
                "the real Send creates exactly one new thread and dispatches one in-process image turn");
            var newId = vm.ActiveThread?.ThreadId ?? throw new InvalidOperationException("No authored conversation after send");
            using var fresh = SqliteOrchestrationEngine.OpenCurrentSchema(storePath);
            var newThread = fresh.GetThread(newId) ?? throw new InvalidOperationException("No SQLite thread after send");
            var turn = newThread.Turns.Single();
            var outbound = driver.Seen.Task.Result;
            Require(driver.Calls == 1 && outbound.Selection == selection && outbound.WorkingDirectory == repo &&
                    outbound.Attachments is [{ Name: fileName, MimeType: "image/png" } received] &&
                    File.ReadAllBytes(received.FilePath).SequenceEqual(bytes),
                "the exact original local image reaches only the authorized mock provider once");
            Require(turn.UserMessage == "" &&
                    turn.Attachments is [{ Name: fileName, MimeType: "image/png" } persisted] &&
                    ProjectWorkspace.ContainsFolder(attachmentRoot, persisted.FilePath) &&
                    File.ReadAllBytes(persisted.FilePath).SequenceEqual(bytes) && File.ReadAllBytes(originalFile).SequenceEqual(bytes),
                "image-only title computation does not synthesize message text or alter the stored verified PNG");
            // The old implementation reaches every dispatch/data witness above,
            // but allocates the generic New conversation title rather than this.
            Require(newThread.Title == expectedTitle && vm.ActiveThread?.Title == expectedTitle,
                "the image-only first message has the exact persisted and mounted title Attached image");
            WaitFor(() => sidebar.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.IsEffectivelyVisible && button.DataContext is ThreadRow row &&
                    row.Thread.ThreadId == newId && row.Thread.Title == expectedTitle &&
                    button.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == expectedTitle)),
                "the newly allocated title is actually visible on the mounted sidebar conversation row");
            Require(fresh.ListThreads().Count == 2 && fresh.GetThread(origin.ThreadId)!.Turns.Count == 0 &&
                    fresh.ReadComposerDraft(origin.ThreadId) == sentinel && fresh.ReadComposerQueue().Count == 0,
                "the unrelated existing draft, conversation and queue were not changed");
            Console.WriteLine("Native image-only first message: exact title, verified offline dispatch and byte-identical SQLite receipt.");
        }
        finally
        {
            window?.Close();
            if (workspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
            setLanguage.Invoke(null, [originalLanguage]);
            root.Delete(recursive: true);
        }
    }

    private sealed class ImageOnlyTitleDriver : IStreamingProviderDriver
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "In-process image title fixture";
        public TaskCompletionSource<ProviderTurnRequest> Seen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This fixture must never probe a real provider.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            Seen.TrySetResult(request);
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new(ProviderStreamEventKind.Completed, "Offline image response");
        }
    }
}
