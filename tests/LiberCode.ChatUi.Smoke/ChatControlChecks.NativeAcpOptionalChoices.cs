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
    internal static void NativeAcpOptionalChoices()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        using var shape = JsonDocument.Parse("""
            {"mode":"form","message":"Configure run","requestedSchema":{"type":"object","properties":{
              "extras":{"type":"boolean"},"mode":{"type":"string","enum":["","fast"]},
              "confirm":{"type":"boolean"},"tier":{"type":"string","enum":["free","pro"]}
            },"required":["confirm","tier"]}}
            """);
        using var control = JsonDocument.Parse("""
            {"mode":"form","message":"Configure run","requestedSchema":{"type":"object","properties":{
              "tier":{"type":"string","enum":["free","pro"]}
            },"required":["tier"]}}
            """);
        var root = Directory.CreateTempSubdirectory("lc-acp-optional-choices-");
        var panel = new ComposerProviderQuestionPanel();
        var window = new Window { Width = 560, Height = 470, Content = panel };
        var parse = typeof(ProviderUserQuestion).GetMethod("ParseOpenCodeElicitation",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var ctor = typeof(ComposerProviderQuestion).GetConstructors(hidden).Single();
        var take = typeof(ProviderUserQuestion).GetMethod("TakeAnswerAsync", hidden)!;
        try
        {
            window.Show();
            var baseline = Open(control);
            Require(baseline is not null, "the unchanged single-choice string shape parses through the owned ACP entry point");
            try
            {
                var model = Mount(baseline!);
                Require(panel.IsEffectivelyVisible && model.Header == "tier" && !ByCommand(model.SubmitCommand).IsEffectivelyEnabled,
                    "the required baseline enum needs a real mounted selection");
                Choose(model, "pro");
                Require(model.Choices[1].IsSelected && ByCommand(model.SubmitCommand).IsEffectivelyEnabled && baseline!.IsPending,
                    "baseline click selects but does not submit the exact pending request");
            }
            finally { baseline!.TryCancel(); }
            Console.WriteLine("W1153 ACP choice positive control: unchanged tier enum parses, mounts and selects through the real card.");

            Run(explicitOptional: false);
            Run(explicitOptional: true);
            Console.WriteLine("W1153 ACP choice accepted: both mounted submissions preserve omitted, false and explicitly empty string values.");
        }
        finally
        {
            window.Close();
            root.Delete(recursive: true);
        }

        ProviderUserQuestion? Open(JsonDocument form) =>
            (ProviderUserQuestion?)parse.Invoke(null, ["acp-optional-choices", form.RootElement, root.FullName]);

        ComposerProviderQuestion Mount(ProviderUserQuestion request)
        {
            var model = (ComposerProviderQuestion)ctor.Invoke([request, (Func<bool>)(() => request.IsPending)]);
            panel.DataContext = model;
            Pump(130);
            return model;
        }

        Button ByCommand(ICommand command) => panel.GetVisualDescendants().OfType<Button>()
            .Single(button => ReferenceEquals(button.Command, command) && button.IsEffectivelyVisible);

        void Choose(ComposerProviderQuestion model, string label)
        {
            var choice = model.Choices.Single(item => item.Label == label);
            var button = panel.GetVisualDescendants().OfType<Button>().Single(item =>
                ReferenceEquals(item.CommandParameter, choice) && item.IsEffectivelyVisible);
            button.BringIntoView();
            Pump(65);
            Click(window, button);
        }

        void Run(bool explicitOptional)
        {
            var parsed = Open(shape);
            Require(parsed is not null, "W1153 ACP choice semantic gap: native parser rejects the exact Boolean and empty-enum schema.");
            var request = parsed!;
            try
            {
                var model = Mount(request);
                Require(request.Questions.Select(item => (item.Id, item.Required)).SequenceEqual(
                        new[] { ("extras", false), ("mode", false), ("confirm", true), ("tier", true) }),
                    "the mounted ACP request preserves all exact schema fields and required flags");
                Require(model.Header == "extras" && !model.AllowsOther && !model.SupportsAttachments &&
                    model.Choices.Select(choice => choice.Label).SequenceEqual(new[] { "true", "false" }) &&
                    ByCommand(model.NextCommand).IsEffectivelyEnabled, "optional Boolean is a choice and may be skipped");
                if (explicitOptional)
                {
                    Choose(model, "false");
                    Require(model.Choices[1].IsSelected && request.IsPending, "explicit false is selected, not skipped");
                }
                Click(window, ByCommand(model.NextCommand));
                Require(model.Header == "mode" && !model.AllowsOther && !model.SupportsAttachments &&
                    model.Choices.Select(choice => choice.Label).SequenceEqual(new[] { "\"\"", "fast" }) &&
                    ByCommand(model.NextCommand).IsEffectivelyEnabled, "the optional empty enum has a visible literal or may be skipped");
                if (explicitOptional)
                {
                    Choose(model, "\"\"");
                    Require(model.Choices[0].IsSelected && request.IsPending, "explicit empty option is selected, not skipped");
                }
                Click(window, ByCommand(model.NextCommand));
                Require(model.Header == "confirm" && !ByCommand(model.NextCommand).IsEffectivelyEnabled && request.IsPending,
                    "a blank required Boolean cannot advance or complete");
                Choose(model, "true");
                Click(window, ByCommand(model.NextCommand));
                Require(model.Header == "tier" && !ByCommand(model.SubmitCommand).IsEffectivelyEnabled,
                    "a blank required ordinary enum cannot submit");
                Choose(model, "pro");
                Require(request.IsPending && ByCommand(model.SubmitCommand).IsEffectivelyEnabled, "selection stays pending until explicit Submit");
                Click(window, ByCommand(model.SubmitCommand));
                Require(!request.IsPending, "one actual Submit completes the exact owned request");
                var captured = ((Task<string?>)take.Invoke(request, [CancellationToken.None])!).GetAwaiter().GetResult();
                using var reply = JsonDocument.Parse(captured!);
                var expected = explicitOptional
                    ? """{"action":"accept","content":{"extras":false,"mode":"","confirm":true,"tier":"pro"}}"""
                    : """{"action":"accept","content":{"confirm":true,"tier":"pro"}}""";
                Require(reply.RootElement.GetRawText() == expected, "the real ACP wire reply has the exact omitted or typed values");
            }
            finally { request.TryCancel(); }
        }
    }
}
