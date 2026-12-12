using System.Reflection;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeQuestionAnswerRecovery()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var shape = JsonDocument.Parse("""
            {"questions":[{"header":"Shade","question":"Choose a shade","custom":true,
              "options":[{"label":"Incremental","description":"Keep this one"},{"label":"Other","description":"Second preset"}]}]}
            """);
        var png = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMwCLn2HwAEbAJamnjzzQAAAABJRU5ErkJggg==");
        var root = Directory.CreateTempSubdirectory("lc-displaced-answer-");
        var panel = new ComposerProviderQuestionPanel();
        var window = new Window { Width = 560, Height = 440, Content = panel };
        try
        {
            window.Show();
            Run("Maybe this shade", 1);
            Run("", 4);
            Run("Keep the trailing space ", 0);
        }
        finally
        {
            window.Close();
            root.Delete(recursive: true);
        }

        void Run(string text, int count)
        {
            var parse = typeof(ProviderUserQuestion).GetMethod("TryParseOpenCode", BindingFlags.Static | BindingFlags.NonPublic)!;
            object?[] args = ["same-wire-id", shape.RootElement, null, root.FullName];
            Require(parse.Invoke(null, args) is true, "the owned synthetic question accepts local attachments");
            var request = (ProviderUserQuestion)args[2]!;
            var owns = true;
            var model = (ComposerProviderQuestion)typeof(ComposerProviderQuestion).GetConstructors(hidden).Single()
                .Invoke([request, (Func<bool>)(() => owns)]);
            panel.DataContext = model;
            try
            {
                Pump(130);
                var input = panel.GetVisualDescendants().OfType<TextBox>().Single();
                Require(input.IsEffectivelyVisible && input.Focus() && string.IsNullOrEmpty(input.Text) &&
                    model.Attachments.Count == 0 && panel.FindControl<Button>("RestoreCustomAnswerButton")?.IsEffectivelyVisible != true,
                    "a new request gets no answer or undo action from the previous owner");
                if (text.Length > 0) window.KeyTextInput(text);
                Pump(75);
                for (var i = 0; i < count; i++) PickImage(i);
                var original = model.Attachments.ToArray();
                Require(model.CustomAnswer == text && original.Length == count && model.CanSubmit && request.IsPending,
                    "the native custom answer owns the typed text and the selected image snapshots");
                Choose(0);
                Require(model.Choices[0].IsSelected && request.IsPending && model.CustomAnswer == "",
                    "clicking the first preset selected it and displaced the custom text without submitting");
                Require(model.Attachments.Count == 0 && request.AttachmentsFor("0").Count == 0,
                    $"the chosen preset must not inherit custom files: shown={model.Attachments.Count}, active={request.AttachmentsFor("0").Count}");
                Require(panel.FindControl<Button>("RestoreCustomAnswerButton") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "a displaced answer can be restored from the native question card");
                var undo = panel.FindControl<Button>("RestoreCustomAnswerButton")!;
                Choose(1);
                Require(model.Choices[1].IsSelected && undo.IsEffectivelyVisible, "changing presets retains the same displaced answer");
                owns = false;
                Require(!undo.Command!.CanExecute(undo.CommandParameter), "an inactive card cannot restore another owner's answer");
                undo.Command!.Execute(undo.CommandParameter);
                Require(model.Choices[1].IsSelected && model.Attachments.Count == 0, "a stale restore is inert");
                owns = true;
                Click(window, undo);
                Require(request.IsPending && (input.Text ?? "") == text && model.CustomAnswer == text &&
                    model.Choices.All(choice => !choice.IsSelected) && model.Attachments.SequenceEqual(original) &&
                    model.CanSubmit && !undo.IsEffectivelyVisible,
                    "one real click restores the exact answer and file identities, including at full capacity");
                Choose(0);
                var submit = panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    ReferenceEquals(button.Command, model.SubmitCommand));
                Click(window, submit);
                Require(!request.IsPending && !undo.IsEffectivelyVisible, "only explicit local Submit completes the question");
                var take = typeof(ProviderUserQuestion).GetMethod("TakeAnswerAsync", hidden)!;
                var captured = ((Task<string?>)take.Invoke(request, [CancellationToken.None])!).GetAwaiter().GetResult();
                using var reply = JsonDocument.Parse(captured!);
                var answers = reply.RootElement.GetProperty("answers");
                Require(answers.GetArrayLength() == 1 && answers[0].GetArrayLength() == 1 &&
                    answers[0][0].GetString() == "Incremental" &&
                    !Directory.EnumerateFiles(root.FullName, "*", SearchOption.AllDirectories).Any(),
                    "the captured local answer contains only the preset; no file reference or parked snapshot remains");

                void Choose(int index)
                {
                    var button = panel.GetVisualDescendants().OfType<Button>().Single(candidate =>
                        ReferenceEquals(candidate.CommandParameter, model.Choices[index]));
                    button.BringIntoView();
                    Pump(75);
                    Click(window, button);
                }

                void PickImage(int index)
                {
                    // Use the native post-picker path with a one-pixel local PNG, no desktop dialog or provider.
                    var type = typeof(ComposerProviderQuestion);
                    var pick = type.GetMethod("BeginAttachmentPick", hidden)!.Invoke(model, null)!;
                    using var source = new MemoryStream(png, writable: false);
                    try
                    {
                        var import = (Task)type.GetMethod("AddPickedAttachmentAsync", hidden)!
                            .Invoke(model, [pick, $"shade-{index}.png", source])!;
                        for (var n = 0; n < 300 && !import.IsCompleted; n++) Pump(10);
                        Require(import.IsCompletedSuccessfully, "the synthetic image was copied into the question's own store");
                    }
                    finally { type.GetMethod("EndAttachmentPick", hidden)!.Invoke(model, [pick]); }
                    Pump(35);
                }
            }
            finally { request.TryCancel(); }
        }
    }
}
