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
    internal static void NativeAcpArrayMinimum()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        using var shape = JsonDocument.Parse("""
            {"mode":"form","message":"Choose","requestedSchema":{"type":"object","properties":{
              "targets":{"type":"array","minItems":1,"items":{"type":"string","enum":["web","mobile"]}},
              "extras":{"type":"array","items":{"type":"string","enum":["web","mobile"]}},
              "platforms":{"type":"array","minItems":1,"items":{"type":"string","enum":["web","mobile"]}},
              "pair":{"type":"array","minItems":2,"items":{"type":"string","enum":["web","mobile"]}}
            },"required":["targets","pair"]}}
            """);
        var root = Directory.CreateTempSubdirectory("lc-acp-array-minimum-");
        var panel = new ComposerProviderQuestionPanel();
        var window = new Window { Width = 560, Height = 470, Content = panel };
        ProviderUserQuestion? request = null;
        try
        {
            var parse = typeof(ProviderUserQuestion).GetMethod("ParseOpenCodeElicitation",
                BindingFlags.NonPublic | BindingFlags.Static)!;
            request = (ProviderUserQuestion?)parse.Invoke(null, ["acp-array-minimum", shape.RootElement, root.FullName]);
            Require(request is not null, "the exact frozen array schema is accepted by the real native ACP parser");
            var active = request!;
            Require(active.Questions.Select(item => (item.Id, item.Required, item.Multiple)).SequenceEqual(
                    new[] { ("targets", true, true), ("extras", false, true), ("platforms", false, true), ("pair", true, true) }),
                "the native request preserves all four exact schema fields and their required flags");
            var model = (ComposerProviderQuestion)typeof(ComposerProviderQuestion).GetConstructors(hidden).Single()
                .Invoke([active, (Func<bool>)(() => active.IsPending)]);
            panel.DataContext = model;
            window.Show();
            Pump(140);
            Require(panel.IsEffectivelyVisible && model.Header == "targets" && !ByCommand(model.NextCommand).IsEffectivelyEnabled,
                "the real mounted card refuses a blank required target");
            Choose("web");
            Require(ByCommand(model.NextCommand).IsEffectivelyEnabled && active.IsPending,
                "the first required target can advance after a real selection, without submitting");
            Click(window, ByCommand(model.NextCommand));
            Require(model.Header == "extras" && model.Choices.All(choice => !choice.IsSelected) &&
                ByCommand(model.NextCommand).IsEffectivelyEnabled, "the explicit empty zero-minimum field can advance");
            Click(window, ByCommand(model.NextCommand));
            Require(model.Header == "platforms" && model.Choices.Select(choice => choice.Label).SequenceEqual(new[] { "web", "mobile" }) &&
                model.Choices.All(choice => !choice.IsSelected) && !model.SupportsAttachments && active.IsPending,
                "positive control: unchanged frozen optional-minimum shape reaches the real mounted controls");
            Console.WriteLine("W1152 ACP array positive control: exact ordered multi-choice fields mounted and required target selected.");
            Require(ByCommand(model.NextCommand).IsEffectivelyEnabled,
                "W1152 ACP array semantic gap: blank optional minItems:1 cannot advance on the mounted card.");
            Click(window, ByCommand(model.NextCommand));

            Require(model.Header == "pair" && !ByCommand(model.SubmitCommand).IsEffectivelyEnabled,
                "a required two-choice field cannot submit when empty");
            Choose("web");
            Require(model.Choices[0].IsSelected && !ByCommand(model.SubmitCommand).IsEffectivelyEnabled && active.IsPending,
                "one valid choice does not satisfy the required pair");
            Choose("mobile");
            Require(ByCommand(model.SubmitCommand).IsEffectivelyEnabled, "exactly two distinct choices enable submit");
            Choose("mobile");
            Require(!ByCommand(model.SubmitCommand).IsEffectivelyEnabled && active.IsPending,
                "removing a choice disables submit again without completing the request");
            Choose("mobile");
            Click(window, ByCommand(model.SubmitCommand));
            Require(!active.IsPending, "one real Submit completes the exact owned request");
            var take = typeof(ProviderUserQuestion).GetMethod("TakeAnswerAsync", hidden)!;
            var captured = ((Task<string?>)take.Invoke(active, [CancellationToken.None])!).GetAwaiter().GetResult();
            using var reply = JsonDocument.Parse(captured!);
            Require(reply.RootElement.GetRawText() ==
                """{"action":"accept","content":{"targets":["web"],"extras":[],"pair":["web","mobile"]}}""",
                "the local wire answer retains zero-minimum extras, omits platforms and preserves the ordered pair");
            Console.WriteLine("W1152 ACP array accepted: mounted controls omit optional positive-minimum empty selection and enforce the required pair.");

            Button ByCommand(ICommand command) => panel.GetVisualDescendants().OfType<Button>()
                .Single(button => ReferenceEquals(button.Command, command) && button.IsEffectivelyVisible);
            void Choose(string label)
            {
                var choice = model.Choices.Single(item => item.Label == label);
                var button = panel.GetVisualDescendants().OfType<Button>().Single(item =>
                    ReferenceEquals(item.CommandParameter, choice) && item.IsEffectivelyVisible);
                button.BringIntoView();
                Pump(65);
                Click(window, button);
            }
        }
        finally
        {
            request?.TryCancel();
            window.Close();
            root.Delete(recursive: true);
        }
    }
}
