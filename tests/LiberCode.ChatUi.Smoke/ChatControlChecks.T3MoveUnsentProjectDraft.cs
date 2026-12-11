using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Input;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3MoveUnsentProjectDraft()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-project-draft-move-");
        try
        {
            var db = Path.Combine(folder.FullName, "workspace.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            var source = folder.CreateSubdirectory("source");
            var target = folder.CreateSubdirectory("target");
            var collision = folder.CreateSubdirectory("collision");
            var chosen = new ModelSelection("draft-move-fixture", ProviderDriverKind.Claude, "fixture-chosen", "");
            var otherModel = chosen with { ModelId = "fixture-default" };
            store.CreateThread("source", "Source", "Unchanged conversation", chosen);
            store.WriteSetting("project.location:source", source.FullName);
            store.WriteSetting("project.location:target", target.FullName);
            store.WriteSetting("project.location:collision", collision.FullName);
            store.WriteSetting(ProjectConfiguration.SettingKey("source"), new ProjectConfiguration { DefaultModel = chosen }.Serialize());
            store.WriteSetting(ProjectConfiguration.SettingKey("target"), new ProjectConfiguration { DefaultModel = otherModel }.Serialize());
            var image = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg==");
            var originalFile = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(image)), "reference.png", "image/png", image.Length);
            using (var bytes = new MemoryStream(image))
                Task.Run(() => store.QueuedFiles.SaveAsync(originalFile, bytes, CancellationToken.None)).GetAwaiter().GetResult();
            const string original = "  Plan the next project\n";
            var originalRevision = store.WriteProjectComposerDraft("source", original, null, [originalFile])!;
            var collisionRevision = store.WriteProjectComposerDraft("collision", "", null, [originalFile])!;
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
            var type = typeof(MainWindowViewModel);
            var provider = new ProviderInstanceInfo(chosen.InstanceId, chosen.Driver, "Fixture", "", true, true, [
                new(chosen.ModelId, "Chosen model", chosen.Driver, [], ""),
                new(otherModel.ModelId, "Other project default", otherModel.Driver, [], "")
            ]);
            var workspace = new MainWindowViewModel(store, staticPreview: false);
            try
            {
                type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, new[] { provider });
                OpenProject(workspace, "source");
                var move = type.GetProperty("MoveProjectComposerDraftCommand")?.GetValue(workspace) as ICommand;
                Require(move is not null, "there is an explicit desktop command that moves rather than merely switches the draft");
                var identity = typeof(SqliteOrchestrationEngine).GetMethod("ReadProjectComposerDraftIdentity")!;
                var before = identity.Invoke(store, ["source"])!;
                var draftId = (string)before.GetType().GetProperty("DraftId")!.GetValue(before)!;
                move!.Execute(workspace.Projects.Single(project => project.Id == "collision"));
                Require(workspace.ComposerText == original && workspace.DraftProject?.Id == "source" &&
                    store.ReadProjectComposerDraft("collision")?.Revision == collisionRevision &&
                    store.ReadProjectComposerDraft("source")?.Revision == originalRevision,
                    "an attachment-only destination is occupied and cannot overwrite or consume a draft");

                move.Execute(workspace.Projects.Single(project => project.Id == "target"));
                Require(workspace.DraftProject?.Id == "target" && workspace.ComposerText == original &&
                    workspace.Attachments.Single().Name == originalFile.Name,
                    "the explicit command moves the displayed rich draft into the known-empty project");

                // Model a second window with the source's old revision and an
                // empty-destination view captured just before the move.
                using (var stale = SqliteOrchestrationEngine.OpenCurrentSchema(db))
                {
                    Require(stale.WriteProjectComposerDraft("source", "Old window", originalRevision) is null &&
                        stale.WriteProjectComposerDraft("target", "Old empty destination", null) is null,
                        "a stale window cannot recreate the old mapping or overwrite the moved draft");
                }
                using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var saved = reopened.ReadProjectComposerDraft("target");
                var after = identity.Invoke(reopened, ["target"])!;
                Require(saved is { } moved && moved.Body == original &&
                    moved.Attachments.SequenceEqual([originalFile]) &&
                    Equals(after.GetType().GetProperty("DraftId")!.GetValue(after), draftId) &&
                    Equals(after.GetType().GetProperty("Model")!.GetValue(after), chosen) &&
                    reopened.ReadProjectComposerDraft("source") is null &&
                    File.ReadAllBytes(reopened.QueuedFiles.PathFor(originalFile)).SequenceEqual(image),
                    "reopen resolves the same stable ID, body, model, and intact attachment in the new project only");
                var restarted = new MainWindowViewModel(reopened, staticPreview: false);
                try
                {
                    type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(restarted, new[] { provider });
                    OpenProject(restarted, "target");
                    Require(restarted.ComposerText == original && restarted.SelectedModel?.Id == chosen.ModelId,
                        "opening the moved draft after restart restores its exact model, not the target's different default");
                }
                finally { type.GetMethod("CloseOrchestration", hidden)!.Invoke(restarted, []); }
            }
            finally { type.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []); }

            void OpenProject(MainWindowViewModel view, string project) =>
                type.GetMethod("OpenProjectDraft", hidden)!.Invoke(view, [view.Projects.Single(item => item.Id == project)]);
        }
        finally { folder.Delete(recursive: true); }
    }
}
