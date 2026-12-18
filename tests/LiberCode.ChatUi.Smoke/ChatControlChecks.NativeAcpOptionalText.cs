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
    internal static void NativeAcpOptionalText()
    {
        const string empty = """{"action":"accept","content":{"notes":""}}""";
        const string omitted = """{"action":"accept","content":{}}""";
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        var root = Directory.CreateTempSubdirectory("lc-acp-optional-text-");
        var panel = new ComposerProviderQuestionPanel();
        var window = new Window { Width = 560, Height = 470, Content = panel };
        var parse = typeof(ProviderUserQuestion).GetMethod("ParseOpenCodeElicitation",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var ctor = typeof(ComposerProviderQuestion).GetConstructors(hidden).Single();
        var take = typeof(ProviderUserQuestion).GetMethod("TakeAnswerAsync", hidden)!;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            window.Show();
            var required = Form(required: true, minimum: 0);
            try
            {
                var model = Mount(required);
                var pending = Take(required);
                Require(!Submit(model).IsEffectivelyEnabled && !pending.IsCompleted && required.IsPending,
                    "untouched required text cannot submit");
                Type(model, " ");
                Require(!Submit(model).IsEffectivelyEnabled && !pending.IsCompleted && required.IsPending,
                    "required whitespace cannot submit");
                foreach (var invalid in new string[][] { [], [""], [" "] })
                    Require(!required.TryAnswer(new Dictionary<string, IReadOnlyList<string>> { ["notes"] = invalid })
                        && !pending.IsCompleted && required.IsPending, "required invalid direct reply leaves the same request pending");
                Type(model, "text");
                Require(Complete(required, model, pending) ==
                    """{"action":"accept","content":{"notes":"text"}}""", "required actual text submits once");
            }
            finally { required.TryCancel(); }

            Require(RunOptional(minimum: 1, typeWhitespace: false) == omitted,
                "positive minimum optional text can still be skipped rather than sending invalid text");
            Console.WriteLine("W1156 ACP optional text positive control: real mounted required text validates; skipped positive minimum stays absent.");
            var untouched = RunOptional(minimum: 0, typeWhitespace: false);
            var whitespace = RunOptional(minimum: 0, typeWhitespace: true);
            Require(!(untouched == omitted && whitespace == omitted),
                "W1156 ACP optional text semantic gap: both mounted blank submissions omitted notes.");
            Require(untouched == empty && whitespace == empty,
                "both mounted submissions produce a single exact empty text field");
            Console.WriteLine("W1156 ACP optional text accepted: untouched and typed whitespace submit exact empty text; required blank remains pending.");
        }
        finally
        {
            window.Close();
            root.Delete(recursive: true);
        }

        ProviderUserQuestion Form(bool required, int minimum)
        {
            const string optionalForm = """{"mode":"form","message":"Review notes","requestedSchema":{"type":"object","properties":{"notes":{"type":"string","minLength":0}},"required":[]}}""";
            var wire = minimum == 1 ? optionalForm.Replace("minLength\":0", "minLength\":1", StringComparison.Ordinal) : optionalForm;
            if (required) wire = wire.Replace("required\":[]", "required\":[\"notes\"]", StringComparison.Ordinal);
            using var form = JsonDocument.Parse(wire);
            var request = (ProviderUserQuestion?)parse.Invoke(null, ["acp-optional-text", form.RootElement, root.FullName]);
            Require(request is not null && request.Questions.Count == 1 && request.Questions[0].Required == required,
                "one exact ACP field parsed with the requested required flag");
            return request!;
        }

        ComposerProviderQuestion Mount(ProviderUserQuestion request)
        {
            var model = (ComposerProviderQuestion)ctor.Invoke([request, (Func<bool>)(() => request.IsPending)]);
            panel.DataContext = model;
            Pump(130);
            Require(panel.IsEffectivelyVisible && model.Header == "notes" && model.AllowsOther && Editor().Text is null or "",
                "the exact empty free-text field mounts without a preset answer");
            return model;
        }

        TextBox Editor() => panel.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsEffectivelyVisible);
        Button Submit(ComposerProviderQuestion model) => panel.GetVisualDescendants().OfType<Button>()
            .Single(button => ReferenceEquals(button.Command, model.SubmitCommand) && button.IsEffectivelyVisible);
        Task<string?> Take(ProviderUserQuestion request) => (Task<string?>)take.Invoke(request, [deadline.Token])!;
        void Type(ComposerProviderQuestion model, string value)
        {
            var editor = Editor();
            Require(editor.Focus() || editor.IsFocused, "the mounted free-text input can take focus");
            editor.SelectAll();
            window.KeyTextInput(value);
            Pump(60);
            Require(editor.Text == value && model.CustomAnswer == value, "real editor input reaches the draft unchanged");
        }

        string Complete(ProviderUserQuestion request, ComposerProviderQuestion model, Task<string?> pending)
        {
            Require(Submit(model).IsEffectivelyEnabled && request.IsPending && !pending.IsCompleted,
                "the exact request is pending until the enabled mounted button is clicked");
            Click(window, Submit(model));
            Require(!request.IsPending && !model.SubmitCommand.CanExecute(null), "the click finishes the request once");
            var answer = pending.GetAwaiter().GetResult();
            Require(answer is not null && Take(request).GetAwaiter().GetResult() is null,
                "the same owned pending reader receives the only reply");
            return answer!;
        }

        string RunOptional(int minimum, bool typeWhitespace)
        {
            var request = Form(required: false, minimum: minimum);
            try
            {
                var model = Mount(request);
                if (typeWhitespace) Type(model, " ");
                return Complete(request, model, Take(request));
            }
            finally { request.TryCancel(); }
        }
    }
}
