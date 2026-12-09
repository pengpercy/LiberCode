using System.Security.Cryptography;
using Avalonia.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void ProjectStash()
    {
        T3WorktreeContainerAdmission();
        T3NativePromptLinkReview();
        var dir = Directory.CreateTempSubdirectory("libercode-project-stash-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(dir.FullName, "workspace.db"));
            store.WriteSetting("project.location:fixture-project", dir.FullName);
            var source = store.CreateThread("fixture-project", "Fixture", "Source", Selection);
            var dest = store.CreateThread("fixture-project", "Fixture", "Destination", Selection);
            var reply = store.AppendTurn(source.ThreadId, "old", "reply", Selection).TurnId;
            var bytes = "stash fixture"u8.ToArray();
            var file = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)), "fixture.txt", "text/plain", bytes.Length);
            Task.Run(async () =>
            {
                using var content = new MemoryStream(bytes);
                await store.QueuedFiles.SaveAsync(file, content, default);
            }).GetAwaiter().GetResult();
            store.WriteComposerDraft(source.ThreadId, "copy with file", reply, [file]);
            Require(store.TryStashComposerDraft(source.ThreadId, "copy with file", reply, [file]), "rich source draft is stashed");
            var viewModel = new MainWindowViewModel(store) { ActiveThread = dest };
            var composer = new Composer { DataContext = viewModel };
            var window = new Window { Content = composer, Width = 930, Height = 680 };
            window.Show();
            try
            {
                Pump(220);
                Require(viewModel.ActiveThread?.ThreadId == dest.ThreadId, "same-project local workspace is shown");
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var menu = input.ContextMenu!;
                menu.Open(input);
                Pump(120);
                var submenu = menu.Items.OfType<MenuItem>().Single(item => item.Name == "ComposerProjectStashes");
                var choice = submenu.Items.OfType<MenuItem>().Single();
                var label = choice.Header?.ToString() ?? "";
                Require(label.Contains("Source", StringComparison.Ordinal) &&
                    (label.Contains("without reply reference", StringComparison.Ordinal) || label.Contains("不带入回复引用", StringComparison.Ordinal)),
                    "real menu names the source and explains unavailable cross-thread reply");
                var command = choice.Command!;
                var parameter = choice.CommandParameter;
                menu.Close();
                Require(command.CanExecute(parameter), "project stash choice is enabled");
                command.Execute(parameter);
                for (var attempt = 0; viewModel.ComposerText == "" && attempt < 30; attempt++) Pump(20);
                Require(viewModel.ComposerText == "copy with file" && viewModel.ReplyDraft is null &&
                    viewModel.Attachments.Single().Name == "fixture.txt", "production composer restores text and verified attachment without the old reply");
                var persisted = store.ReadFullComposerDraftState(dest.ThreadId);
                Require(persisted is not null && persisted.Value.Attachments.Single() == file &&
                    store.ListThreadComposerStash(source.ThreadId).Count == 0 && store.GetThread(dest.ThreadId)!.Turns.Count == 0,
                    "only the destination draft is updated; consuming the stash never sends");
            }
            finally { window.Close(); }
        }
        finally { dir.Delete(recursive: true); }
        OwnerDraftExchangeAcceptance();
        Console.WriteLine("Project stash: cross-platform menu transfers a verified local attachment and strips the source reply.");
    }
}
