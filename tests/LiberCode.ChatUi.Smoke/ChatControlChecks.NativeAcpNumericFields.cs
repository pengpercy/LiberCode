using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeAcpNumericFields()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        using var shape = JsonDocument.Parse("""
            {"mode":"form","message":"Configure limits","requestedSchema":{"type":"object",
              "properties":{"limit":{"type":"integer"},"ratio":{"type":"number"},
                            "retries":{"type":"integer"},"threshold":{"type":"number"}},
              "required":["retries","threshold"]}}
            """);
        using var supportedShape = JsonDocument.Parse("""
            {"mode":"form","message":"Configure limits","requestedSchema":{"type":"object",
              "properties":{"limit":{"type":"string"},"ratio":{"type":"string"},
                            "retries":{"type":"string"},"threshold":{"type":"string"}},
              "required":["retries","threshold"]}}
            """);
        var root = Directory.CreateTempSubdirectory("lc-acp-number-");
        var panel = new ComposerProviderQuestionPanel();
        var window = new Window { Width = 560, Height = 440, Content = panel };
        var ctor = typeof(ComposerProviderQuestion).GetConstructors(hidden).Single();
        var parse = typeof(ProviderUserQuestion).GetMethod("ParseOpenCodeElicitation",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        ProviderUserQuestion? Open(JsonDocument form) =>
            (ProviderUserQuestion?)parse.Invoke(null, ["acp-number-fixture", form.RootElement, root.FullName]);
        try
        {
            var owns = true;
            window.Show();
            var baseline = Open(supportedShape);
            Require(baseline is not null, "the owned ACP parser accepts the corresponding string form");
            var baselineModel = Mount(baseline!);
            Require(panel.IsEffectivelyVisible && baselineModel.Header == "limit" && (Editor().Focus() || Editor().IsFocused) &&
                ButtonFor(baselineModel.NextCommand).IsEffectivelyEnabled && baseline!.IsPending,
                "positive shape: mounted native ACP card supports an optional string through the real parser");
            baseline!.TryCancel();
            Console.WriteLine("W1151 ACP numeric positive control: native parser and mounted card accept exact string companion.");

            var parsed = Open(shape);
            Require(parsed is not null, "W1151 ACP numeric semantic gap: plain numeric schema rejected by native parser.");
            var request = parsed!;
            try
            {
                var model = Mount(request);
                Require(request.Questions.Select(item => (item.Id, item.Required)).SequenceEqual(
                        new[] { ("limit", false), ("ratio", false), ("retries", true), ("threshold", true) }),
                    "the owned request preserves the frozen numeric field order and required flags");
                Require(model.Header == "limit" && model.CustomAnswer == "" && Editor().IsEffectivelyVisible &&
                    !model.SupportsAttachments, "the optional integer is editable but cannot attach files");
                Click(window, ButtonFor(model.NextCommand));
                Require(model.Header == "ratio" && model.CustomAnswer == "", "blank optional integer may advance");
                Click(window, ButtonFor(model.NextCommand));
                Require(model.Header == "retries" && model.CustomAnswer == "" &&
                    !ButtonFor(model.NextCommand).IsEffectivelyEnabled && request.IsPending,
                    "blank required integer must not advance or complete");
                Enter("3.5");
                Require(!ButtonFor(model.NextCommand).IsEffectivelyEnabled && request.IsPending,
                    "a fractional integer stays editable and cannot advance");
                Enter("3");
                Click(window, ButtonFor(model.NextCommand));
                Require(model.Header == "threshold" && model.CustomAnswer == "" &&
                    !ButtonFor(model.SubmitCommand).IsEffectivelyEnabled, "blank required number cannot submit");
                Enter("1e400");
                Require(!ButtonFor(model.SubmitCommand).IsEffectivelyEnabled && request.IsPending,
                    "nonfinite numeric input cannot complete the request");
                Enter("0.5");
                var submit = ButtonFor(model.SubmitCommand);
                Require(submit.IsEffectivelyEnabled && request.IsPending, "valid input stays pending until explicit submit");
                owns = false;
                Require(!submit.Command!.CanExecute(submit.CommandParameter), "the inactive request owner cannot submit");
                submit.Command!.Execute(submit.CommandParameter);
                Require(request.IsPending, "stale submit is inert");
                owns = true;
                Click(window, submit);
                Require(!request.IsPending, "one real Submit completes the owned request");
                var take = typeof(ProviderUserQuestion).GetMethod("TakeAnswerAsync", hidden)!;
                var captured = ((Task<string?>)take.Invoke(request, [CancellationToken.None])!).GetAwaiter().GetResult();
                using var reply = JsonDocument.Parse(captured!);
                var content = reply.RootElement.GetProperty("content");
                Require(reply.RootElement.GetProperty("action").GetString() == "accept" &&
                    content.EnumerateObject().Select(property => property.Name).SequenceEqual(new[] { "retries", "threshold" }) &&
                    content.GetProperty("retries").ValueKind == JsonValueKind.Number && content.GetProperty("retries").GetInt32() == 3 &&
                    content.GetProperty("threshold").ValueKind == JsonValueKind.Number && content.GetProperty("threshold").GetDouble() == 0.5,
                    "the exact local ACP payload omits blank options and serializes typed JSON numbers");
                Console.WriteLine("W1151 ACP numeric accepted: exact mounted fields omit optional blanks and reply with typed JSON numbers.");
            }
            finally { request.TryCancel(); }

            ComposerProviderQuestion Mount(ProviderUserQuestion request)
            {
                var model = (ComposerProviderQuestion)ctor.Invoke([request, (Func<bool>)(() => owns)]);
                panel.DataContext = model;
                Pump(120);
                return model;
            }
        }
        finally
        {
            window.Close();
            root.Delete(recursive: true);
        }

        TextBox Editor() => panel.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible);
        Button ButtonFor(ICommand command) => panel.GetVisualDescendants().OfType<Button>().Single(button =>
            ReferenceEquals(button.Command, command) && button.IsEffectivelyVisible);
        void Enter(string input)
        {
            var editor = Editor();
            Require(editor.Focus() || editor.IsFocused, "the real mounted numeric answer input can take focus");
            editor.SelectAll();
            window.KeyTextInput(input);
            Pump(60);
            Require(editor.Text == input, "native text input has the requested literal");
        }
    }
}
