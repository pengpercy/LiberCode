using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAcpDuplicateSingleChoice()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string shape = """
            {"mode":"form","message":"Which result should be used?","requestedSchema":{"type":"object","properties":{
              "result":{"type":"string","title":"Result","oneOf":[
                {"const":" first\t","title":"Result","description":"First result"},
                {"const":"second","title":"Result","description":"Second result"}
              ]}
            },"required":["result"]}}
            """;
        using var unique = JsonDocument.Parse(shape.Replace(
            "\"title\":\"Result\",\"description\":\"Second result\"",
            "\"title\":\"Second result\",\"description\":\"Second result\"", StringComparison.Ordinal));
        using var duplicate = JsonDocument.Parse(shape);
        var root = Directory.CreateTempSubdirectory("lc-acp-duplicate-single-");
        var panel = new ComposerProviderQuestionPanel();
        var window = new Window { Width = 560, Height = 440, Content = panel };
        var parse = typeof(ProviderUserQuestion).GetMethod("ParseOpenCodeElicitation",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var ctor = typeof(ComposerProviderQuestion).GetConstructors(hidden).Single();
        var take = typeof(ProviderUserQuestion).GetMethod("TakeAnswerAsync", hidden)!;
        try
        {
            window.Show();
            var baseline = Open(unique);
            Require(baseline is not null, "unique titles parse through the real native ACP entry point");
            ProviderQuestionChoice externalLabel;
            try
            {
                var companion = Mount(baseline!);
                Require(panel.IsEffectivelyVisible && companion.Choices.Select(item => item.Label)
                        .SequenceEqual(new[] { "Result", "Second result" }) && !ByCommand(companion.SubmitCommand).IsEffectivelyEnabled,
                    "the unique-title companion mounts with an unanswered required single choice");
                externalLabel = companion.Choices[0];
                Choose(companion, 0);
                Require(externalLabel.IsSelected && !companion.Choices[1].IsSelected && baseline!.IsPending,
                    "positive control: a real click chooses only the first companion option");
            }
            finally { baseline!.TryCancel(); }
            Console.WriteLine("W1155 ACP single choice positive control: real mounted distinct-title companion selects its first option.");

            var parsed = Open(duplicate);
            Require(parsed is not null, "W1155 ACP single choice semantic gap: distinct raw single choices with the same visible title are rejected.");
            var request = parsed!;
            try
            {
                var model = Mount(request);
                Require(!model.AllowsOther && !model.SupportsAttachments &&
                    model.Choices.Select(item => (item.Label, item.Description, item.IsMultiple)).SequenceEqual(
                        new[] { ("Result", "First result", false), ("Result", "Second result", false) }),
                    "real single-choice controls retain both descriptions under the shared title");
                Choose(model, 0);
                Require(model.Choices[0].IsSelected && !model.Choices[1].IsSelected && request.IsPending,
                    "the actual known selection picks the first raw identity alone");
                var selected = model.Choices.Where(choice => choice.IsSelected).ToArray();
                var feedback = model.Feedback;
                var submit = ByCommand(model.SubmitCommand);
                var canSubmit = model.SubmitCommand.CanExecute(null);
                var pendingReply = TakeReply(request);
                Require(selected.Length == 1 && ReferenceEquals(selected[0], model.Choices[0]) &&
                    canSubmit && submit.IsEffectivelyEnabled && !pendingReply.IsCompleted,
                    "one bounded draft choice is ready, but the local ACP receiver still waits");
                // This is a real option from the prior mounted request, not a fake browser event.
                Require(!model.ChooseCommand.CanExecute(externalLabel), "a same-label prior option is not executable");
                model.ChooseCommand.Execute(externalLabel);
                Require(!request.TryAnswer(new Dictionary<string, string> { ["result"] = "Result" }),
                    "the unrecognized bare label cannot complete the owned request");
                Pump(110);
                var after = model.Choices.Where(choice => choice.IsSelected).ToArray();
                Require(after.Length == selected.Length && ReferenceEquals(after[0], selected[0]) &&
                    model.Feedback == feedback && model.SubmitCommand.CanExecute(null) == canSubmit &&
                    ReferenceEquals(ByCommand(model.SubmitCommand), submit) && submit.IsEffectivelyEnabled &&
                    request.IsPending && !pendingReply.IsCompleted,
                    "the prior option and bare label leave selection identity/count, feedback, submit and pending receiver unchanged");
                Click(window, submit);
                for (var i = 0; i < 150 && !pendingReply.IsCompleted; i++) Pump(10);
                Require(!request.IsPending && pendingReply.IsCompletedSuccessfully,
                    "one actual Submit completes the same pending local ACP receiver");
                using var reply = JsonDocument.Parse(pendingReply.GetAwaiter().GetResult()!);
                var content = reply.RootElement.GetProperty("content");
                Require(reply.RootElement.GetProperty("action").GetString() == "accept" &&
                    content.EnumerateObject().Count() == 1 && content.GetProperty("result").ValueKind == JsonValueKind.String &&
                    content.GetProperty("result").GetString() == " first\t",
                    "the reply contains the exact first raw string including its leading space and trailing tab");
                var drained = TakeReply(request);
                Require(drained.IsCompletedSuccessfully && drained.Result is null && !model.SubmitCommand.CanExecute(null),
                    "the selected raw reply can be consumed only once and cannot submit again");
                Console.WriteLine("W1155 ACP single choice accepted: unknown label is inert and the first mounted choice emits its exact raw string.");
            }
            finally { request.TryCancel(); }
        }
        finally
        {
            window.Close();
            root.Delete(recursive: true);
        }

        ProviderUserQuestion? Open(JsonDocument form) =>
            (ProviderUserQuestion?)parse.Invoke(null, ["acp-duplicate-single-choice", form.RootElement, root.FullName]);

        Task<string?> TakeReply(ProviderUserQuestion request) =>
            (Task<string?>)take.Invoke(request, [CancellationToken.None])!;

        ComposerProviderQuestion Mount(ProviderUserQuestion request)
        {
            var model = (ComposerProviderQuestion)ctor.Invoke([request, (Func<bool>)(() => request.IsPending)]);
            panel.DataContext = model;
            Pump(120);
            return model;
        }

        Button ByCommand(ICommand command) => panel.GetVisualDescendants().OfType<Button>()
            .Single(button => ReferenceEquals(button.Command, command) && button.IsEffectivelyVisible);

        void Choose(ComposerProviderQuestion model, int index)
        {
            var button = panel.GetVisualDescendants().OfType<Button>().Single(item =>
                ReferenceEquals(item.CommandParameter, model.Choices[index]) && item.IsEffectivelyVisible);
            button.BringIntoView();
            Pump(65);
            Click(window, button);
        }
    }
}
