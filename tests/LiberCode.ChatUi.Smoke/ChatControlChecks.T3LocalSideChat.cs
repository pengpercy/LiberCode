using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3LocalSideChat()
    {
        if (OperatingSystem.IsWindows()) return;
        var fixture = Directory.CreateTempSubdirectory("libercode-local-side-chat-");
        try
        {
            var db = Path.Combine(fixture.FullName, "workspace.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            var selection = new ModelSelection("side-fixture", ProviderDriverKind.Claude, "fixture-model", "");
            var source = store.CreateThread("fixture", "Fixture", "Main", selection, RuntimeMode.ApprovalRequired);
            store.WriteSetting("project.location:fixture", fixture.FullName);
            var original = store.AppendTurn(source.ThreadId, "Root prompt", "Root answer", selection);
            var executable = Path.Combine(fixture.FullName, "should-not-launch");
            var profile = fixture.CreateSubdirectory("profile").FullName;
            File.WriteAllText(executable, "#!/bin/sh\nexit 17\n");
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var workspace = new MainWindowViewModel(store, staticPreview: false);
            var type = typeof(MainWindowViewModel);
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            var driver = new LocalSideChatFixtureDriver();
            var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(workspace)!;
            ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter).GetField("_drivers", hidden)!
                .GetValue(router)!)[ProviderDriverKind.Claude] = driver;
            var model = new ModelDescriptor(selection.ModelId, "Fixture model", selection.Driver, [], "");
            var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Fixture Claude", "", true, true,
                [model], new ProviderConfiguration(BinaryPath: executable, HomePath: profile));
            type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, new[] { provider });
            workspace.ActiveThread = null;
            workspace.ActiveThread = store.GetThread(source.ThreadId);
            var confirm = type.GetProperty("ConfirmComposerSideChat", hidden);
            var confirmations = 0;
            var approved = true;
            confirm?.SetValue(workspace, (Func<ThreadRecord, Task<bool>>)(_ =>
            {
                confirmations++;
                return Task.FromResult(approved);
            }));
            type.GetProperty("ComposerAttachmentRootOverride", hidden)?.SetValue(workspace, fixture.CreateSubdirectory("sent").FullName);

            try
            {
                Send("/side explain this");
                Require(confirmations == 1 && driver.Requests.Count == 1 && driver.Requests[0].Prompt == "explain this" &&
                    driver.Requests[0].RuntimeMode == RuntimeMode.ApprovalRequired &&
                    driver.Requests[0].Selection.ModelId == selection.ModelId,
                    "an explicit confirmed local /side prompt starts a new side conversation using the selected model and authority");
                Require(workspace.ComposerText == "" && workspace.ActiveThread?.ThreadId == source.ThreadId,
                    "only the accepted originating draft clears; the active normal conversation stays selected");

                var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg==");
                var descriptor = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(image)), "shot.png", "image/png", image.Length);
                using (var bytes = new MemoryStream(image))
                {
                    var save = store.QueuedFiles.SaveAsync(descriptor, bytes, CancellationToken.None);
                    for (var tick = 0; tick < 300 && !save.IsCompleted; tick++) Pump(20);
                    Require(save.IsCompleted, "the async fixture stores a real image while the UI dispatcher can run");
                    save.GetAwaiter().GetResult();
                }
                var attachment = (ComposerAttachment)typeof(ComposerAttachment).GetMethod("FromQueue", BindingFlags.Static | BindingFlags.NonPublic)!
                    .Invoke(null, [store.QueuedFiles, descriptor])!;
                workspace.Attachments.Add(attachment);
                Send("/side what is in this image?");
                Require(driver.Requests.Count == 2 && driver.Requests[1].Attachments?.Single() is { } received &&
                    received.Name == descriptor.Name && File.ReadAllBytes(received.FilePath).SequenceEqual(image) &&
                    workspace.Attachments.Count == 0,
                    "the fake side provider receives the actual local image and the source attachment clears after success");
                var sent = driver.Requests[1].Attachments!.Single();
                using (var durableSuccess = SqliteOrchestrationEngine.OpenCurrentSchema(db))
                {
                    var rootWithoutImage = durableSuccess.GetThread(source.ThreadId)!;
                    var attachmentTurn = durableSuccess.ListThreads()
                        .Where(thread => thread.LocalSideChatParentId == source.ThreadId)
                        .SelectMany(thread => thread.Turns)
                        .Single(turn => turn.UserMessage == "what is in this image?");
                    var savedImage = attachmentTurn.Attachments?.Single();
                    Require(savedImage == sent && savedImage!.MimeType == descriptor.MimeType &&
                        File.ReadAllBytes(savedImage.FilePath).SequenceEqual(image) &&
                        rootWithoutImage.Turns.All(turn => turn.Attachments is not { Count: > 0 }) &&
                        durableSuccess.ReadFullComposerDraftState(source.ThreadId) is null,
                        "reopening keeps the exact provider image in that side turn alone, not in the main history or draft");
                }

                driver.Fail = true;
                workspace.Attachments.Add(attachment);
                Send("/side leave this draft");
                Require(driver.Requests.Count == 3 && workspace.ComposerText == "/side leave this draft" &&
                    ReferenceEquals(attachment, workspace.Attachments.Single()) &&
                    store.ReadFullComposerDraftState(source.ThreadId)?.Attachments.Single() == descriptor,
                    "failure leaves both the text and unchanged snapshot on the original conversation");
                using (var durableFailure = SqliteOrchestrationEngine.OpenCurrentSchema(db))
                {
                    var retained = durableFailure.ReadFullComposerDraftState(source.ThreadId);
                    Require(retained is { } originalDraft &&
                        originalDraft.Body == "/side leave this draft" && originalDraft.ReplyTurnId is null &&
                        originalDraft.Attachments.SequenceEqual([descriptor]) &&
                        File.ReadAllBytes(durableFailure.QueuedFiles.PathFor(descriptor)).SequenceEqual(image),
                        "before any next edit the reopened original draft retains the unsent prompt and the same intact image snapshot");
                }
                approved = false;
                Send("/side cancelled confirmation");
                Require(driver.Requests.Count == 3 && workspace.ComposerText == "/side cancelled confirmation",
                    "declining confirmation dispatches nothing and keeps the draft");
                approved = true;
                var priorConfirmations = confirmations;
                type.GetProperty(nameof(MainWindowViewModel.SelectedModel))!.SetValue(workspace, null);
                Send("/side without a usable model");
                Require(driver.Requests.Count == 3 && confirmations == priorConfirmations && workspace.ComposerText == "/side without a usable model",
                    "a refused model never confirms, starts, queues or clears the side request");

                using var reopened = new SqliteOrchestrationEngine(db);
                var root = reopened.GetThread(source.ThreadId)!;
                Require(root.Turns.Count == 1 && root.Turns[0].TurnId == original.TurnId &&
                    root.GetType().GetProperty("LocalSideChatParentId")?.GetValue(root) is null &&
                    reopened.ReadComposerQueue().Count == 0,
                    "the root is still a normal conversation with its original transcript and no queued side prompt");
                var children = reopened.ListThreads().Where(thread =>
                    Equals(thread.GetType().GetProperty("LocalSideChatParentId")?.GetValue(thread), source.ThreadId)).ToArray();
                Require(children.Count(child => child.Turns.Any(turn => turn.AssistantMarkdown == "side answer")) == 2 &&
                    children.Select(child => child.ThreadId).Distinct().Count() == children.Length,
                    "the two successful side sends survive reopen in distinct, explicitly related histories");
            }
            finally { type.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []); }

            void Send(string text)
            {
                workspace.ComposerText = text;
                var task = workspace.SendPromptCommand.ExecuteAsync(null);
                for (var elapsed = 0; elapsed < 8000 && !task.IsCompleted; elapsed += 20) Pump(20);
                Require(task.IsCompletedSuccessfully, "the real composer command returns");
                Pump(50);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }

    private sealed class LocalSideChatFixtureDriver : IStreamingProviderDriver
    {
        public bool Fail { get; set; }
        public List<ProviderTurnRequest> Requests { get; } = [];
        public ProviderDriverKind Kind => ProviderDriverKind.Claude;
        public string DisplayName => "Side Chat Fixture";
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No live provider probe is allowed by this fixture.");

        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            await Task.CompletedTask;
            cancellationToken.ThrowIfCancellationRequested();
            yield return Fail ? new(ProviderStreamEventKind.Error, "fixture failure") :
                new(ProviderStreamEventKind.Completed, "side answer");
        }
    }
}
