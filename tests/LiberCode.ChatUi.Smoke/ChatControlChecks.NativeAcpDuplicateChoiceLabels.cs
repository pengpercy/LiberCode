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
    internal static void NativeAcpDuplicateChoiceLabels()
    {
        const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
        const string shape = """
            {"mode":"form","message":"Which result should be used?","requestedSchema":{"type":"object","properties":{
              "result":{"type":"array","title":"Result","minItems":1,"items":{"anyOf":[
                {"const":" first\t","title":"Result","description":"First result"},
                {"const":"second","title":"Result","description":"Second result"}
              ]}}
            },"required":["result"]}}
            """;
        using var unique = JsonDocument.Parse(shape.Replace(
            "\"title\":\"Result\",\"description\":\"Second result\"",
            "\"title\":\"Second result\",\"description\":\"Second result\"", StringComparison.Ordinal));
        using var duplicate = JsonDocument.Parse(shape);
        var root = Directory.CreateTempSubdirectory("lc-acp-duplicate-labels-");
        var panel = new ComposerProviderQuestionPanel();
        var window = new Window { Width = 560, Height = 470, Content = panel };
        var parse = typeof(ProviderUserQuestion).GetMethod("ParseOpenCodeElicitation",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var ctor = typeof(ComposerProviderQuestion).GetConstructors(hidden).Single();
        var take = typeof(ProviderUserQuestion).GetMethod("TakeAnswerAsync", hidden)!;
        try
        {
            window.Show();
            var baseline = Open(unique);
            Require(baseline is not null, "the equivalent unique-title schema parses through the real owned ACP entry point");
            try
            {
                var model = Mount(baseline!);
                Require(panel.IsEffectivelyVisible && model.Choices.Select(choice => choice.Label)
                    .SequenceEqual(new[] { "Result", "Second result" }), "the exact positive-control form mounted with two distinct titles");
                Select(model, 0);
                Require(model.Choices[0].IsSelected && !model.Choices[1].IsSelected && baseline!.IsPending,
                    "positive-control click selects only the first real choice");
            }
            finally { baseline!.TryCancel(); }
            Console.WriteLine("W1154 ACP duplicate labels positive control: real mounted unique-title companion selects the first choice.");

            Run(removeFirst: false, [" first\t", "second"]);
            Run(removeFirst: true, ["second"]);
            Console.WriteLine("W1154 ACP duplicate labels accepted: mounted same-title choices preserve independent selections and exact raw arrays.");
        }
        finally
        {
            window.Close();
            root.Delete(recursive: true);
        }

        ProviderUserQuestion? Open(JsonDocument form) =>
            (ProviderUserQuestion?)parse.Invoke(null, ["acp-duplicate-labels", form.RootElement, root.FullName]);

        ComposerProviderQuestion Mount(ProviderUserQuestion request)
        {
            var model = (ComposerProviderQuestion)ctor.Invoke([request, (Func<bool>)(() => request.IsPending)]);
            panel.DataContext = model;
            Pump(120);
            return model;
        }

        Button ByCommand(ICommand command) => panel.GetVisualDescendants().OfType<Button>()
            .Single(button => ReferenceEquals(button.Command, command) && button.IsEffectivelyVisible);

        void Select(ComposerProviderQuestion model, int index)
        {
            var button = panel.GetVisualDescendants().OfType<Button>().Single(item =>
                ReferenceEquals(item.CommandParameter, model.Choices[index]) && item.IsEffectivelyVisible);
            button.BringIntoView();
            Pump(65);
            Click(window, button);
        }

        void Run(bool removeFirst, string[] expected)
        {
            var parsed = Open(duplicate);
            Require(parsed is not null, "W1154 ACP duplicate labels semantic gap: distinct raw choices with the same visible title are rejected.");
            var request = parsed!;
            try
            {
                var model = Mount(request);
                Require(panel.IsEffectivelyVisible && !model.AllowsOther && !model.SupportsAttachments &&
                    model.Choices.Select(item => (item.Label, item.Description, item.IsMultiple)).SequenceEqual(
                        new[] { ("Result", "First result", true), ("Result", "Second result", true) }),
                    "two distinct mounted controls retain their shared title and individual descriptions");
                Require(!ByCommand(model.SubmitCommand).IsEffectivelyEnabled && request.IsPending,
                    "the exact mandatory question remains pending before selection");
                Select(model, 0);
                Require(model.Choices[0].IsSelected && !model.Choices[1].IsSelected, "first raw identity selects independently");
                Select(model, 1);
                Require(model.Choices.All(choice => choice.IsSelected) && request.IsPending,
                    "second choice does not clear the first even though their titles are equal");
                if (removeFirst)
                {
                    Select(model, 0);
                    Require(!model.Choices[0].IsSelected && model.Choices[1].IsSelected && request.IsPending,
                        "deselecting the first raw identity preserves the second one");
                }
                Click(window, ByCommand(model.SubmitCommand));
                Require(!request.IsPending, "one real Submit completes only the current owned request");
                var captured = ((Task<string?>)take.Invoke(request, [CancellationToken.None])!).GetAwaiter().GetResult();
                using var reply = JsonDocument.Parse(captured!);
                var content = reply.RootElement.GetProperty("content");
                Require(reply.RootElement.GetProperty("action").GetString() == "accept" &&
                    content.EnumerateObject().Count() == 1 && content.GetProperty("result").EnumerateArray()
                        .Select(value => value.GetString()).SequenceEqual(expected),
                    "the local reply contains the exact ordered array of provider raw string values, never labels or synthetic IDs");
            }
            finally { request.TryCancel(); }
        }
    }
}
