using System.Reflection;
using System.Text.Json;
using LiberCode.Providers;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void QuestionAttachmentDraftBoundary()
    {
        const BindingFlags hiddenInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-question-draft-boundary-");
        using var shape = JsonDocument.Parse("""
            {"questions":[
              {"header":"First","question":"First synthetic field","options":[],"custom":true},
              {"header":"Second","question":"Second synthetic field","options":[],"custom":true}
            ]}
            """);
        try
        {
            var request = Read("fixture-one");
            var peer = Read("fixture-two");
            try
            {
                var first = request.Questions[0].Id;
                var second = request.Questions[1].Id;
                Import(request, first, "first.txt");
                Import(request, second, "second.txt");
                Import(peer, first, "peer.txt");
                Require(request.AttachmentsFor(first).Single().Name == "first.txt" &&
                    request.AttachmentsFor(second).Single().Name == "second.txt" &&
                    peer.AttachmentsFor(first).Single().Name == "peer.txt",
                    "two question fields and a separate request keep their picked snapshots apart");

                var ctor = typeof(ComposerProviderQuestion).GetConstructors(hiddenInstance).Single();
                var model = (ComposerProviderQuestion)ctor.Invoke([request, (Func<bool>)(() => true)]);
                var begin = typeof(ComposerProviderQuestion).GetMethod("BeginAttachmentPick", hiddenInstance)!;
                var end = typeof(ComposerProviderQuestion).GetMethod("EndAttachmentPick", hiddenInstance)!;
                var add = typeof(ComposerProviderQuestion).GetMethod("AddPickedAttachmentAsync", hiddenInstance)!;
                model.CustomAnswer = "Keep the typed answer while the card is hidden";

                var stale = begin.Invoke(model, [])!;
                model.ToggleQuestionCommand.Execute(null);
                Require(model.IsCollapsed && Token(stale).IsCancellationRequested, "hiding the question retires the previous picker");
                model.ToggleQuestionCommand.Execute(null);
                var current = begin.Invoke(model, []) ?? throw new InvalidOperationException("Canceled picker blocked a fresh one.");
                try
                {
                    using var neverRead = new MemoryStream("Late synthetic bytes"u8.ToArray());
                    ((Task)add.Invoke(model, [stale, "stale.txt", neverRead])!).GetAwaiter().GetResult();
                    Require(neverRead.Position == 0, "the retired picker cannot add bytes to the new draft");
                    end.Invoke(model, [stale]);
                    Require(!Token(current).IsCancellationRequested && !model.IsEditable,
                        "old picker completion cannot release the new picker's slot");
                }
                finally { end.Invoke(model, [current]); }
                Require(model.IsEditable && request.IsPending && model.Attachments.Single().Name == "first.txt" &&
                    model.CustomAnswer == "Keep the typed answer while the card is hidden",
                    "reopening preserves the exact field's draft without answering it");

                Require(request.TryCancel() && request.AttachmentsFor(first).Count == 0 &&
                    request.AttachmentsFor(second).Count == 0 && peer.IsPending && peer.AttachmentsFor(first).Count == 1,
                    "canceling one request removes only its own snapshots");
            }
            finally { request.TryCancel(); peer.TryCancel(); }
        }
        finally { root.Delete(recursive: true); }

        ProviderUserQuestion Read(string wireId)
        {
            var parse = typeof(ProviderUserQuestion).GetMethod("TryParseOpenCode", BindingFlags.Static | BindingFlags.NonPublic)!;
            object?[] parameters = [wireId, shape.RootElement, null, root.FullName];
            if (parse.Invoke(null, parameters) is true && parameters[2] is ProviderUserQuestion request) return request;
            throw new InvalidOperationException("Synthetic question did not parse.");
        }

        static void Import(ProviderUserQuestion request, string question, string label)
        {
            using var input = new MemoryStream("Synthetic question draft bytes"u8.ToArray());
            // Only the provider data fixture runs off the headless UI thread.
            // Blocking that thread on an async disk-spool continuation would
            // deadlock its Avalonia synchronization context.
            var attached = Task.Run(() => request.ImportAttachmentAsync(question, label, input, CancellationToken.None))
                .GetAwaiter().GetResult();
            Require(attached is not null, "existing local attachment route accepted synthetic bytes");
        }

        static CancellationToken Token(object pick) =>
            (CancellationToken)pick.GetType().GetProperty("Token")!.GetValue(pick)!;
    }
}
