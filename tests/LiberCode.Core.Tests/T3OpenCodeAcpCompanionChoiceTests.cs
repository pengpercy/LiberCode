using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeAcpCompanionChoiceTests
{
    private const string Choice = """
        {"type":"string","title":"Use Postgres for the new service?","description":"Database","oneOf":[
          {"const":"Yes","title":"Yes"},{"const":"No","title":"No"}]}
        """;
    private const string Text = """{"type":"string","title":"Other (type your own)"}""";
    private const string Frozen = """
        {"mode":"form","message":"Answer 2 questions","requestedSchema":{"type":"object","properties":{
          "q0":{"type":"string","title":"Use Postgres for the new service?","description":"Database","oneOf":[
            {"const":"Yes","title":"Yes"},{"const":"No","title":"No"}]},
          "q0__other":{"type":"string","title":"Other (type your own)"},
          "q1":{"type":"string","title":"Deploy to staging first?","description":"Deploy","oneOf":[
            {"const":"Yes","title":"Yes"},{"const":"No","title":"No"}]},
          "q1__other":{"type":"string","title":"Other (type your own)"}
        }}}
        """;

    [Fact]
    public async Task FoldsOptionalSingleChoiceCompanionsAndWritesExactWireKeys()
    {
        // Frozen packages/provider-acp/src/server/elicitationForm.test.ts:6.
        var request = Assert.IsType<ProviderUserQuestion>(Parse(Frozen));
        Assert.True(request.IsPending);
        Assert.True(request.Questions.Select(question => question.Id).SequenceEqual(["q0", "q1"]),
            "native ACP companion-choice red: the two optional single-choice questions and their companion text fields must be presented as exactly two questions");
        Assert.All(request.Questions, q =>
        {
            Assert.True(q.AllowsOther);
            Assert.False(q.Multiple);
            Assert.False(q.Required);
            Assert.Equal(new[] { "Yes", "No" }, q.Options.Select(option => option.Label));
            Assert.False(request.CanAttachTo(q.Id));
            Assert.True(request.MaySkip(q));
        });
        Assert.False(request.CanAttachTo("q0__other"));
        Assert.False(request.CanAttachTo("q1__other"));

        var answers = new Dictionary<string, IReadOnlyList<string>>
        {
            ["q0"] = ["Yes", "No"], ["q1"] = ["Only on Fridays"]
        };
        Assert.False(request.TryAnswer(answers));
        Assert.True(request.IsPending);
        answers["q0"] = ["Yes"];
        answers["q1"] = [new string('x', 4097)];
        Assert.False(request.TryAnswer(answers));
        Assert.True(request.IsPending);
        answers["q1"] = ["Only on Fridays"];
        answers["q1__other"] = ["injected extra wire key"];
        Assert.False(request.TryAnswer(answers));
        Assert.True(request.IsPending);
        answers.Remove("q1__other");
        Assert.True(request.TryAnswer(answers));
        Assert.Equal("""{"action":"accept","content":{"q0":"Yes","q1__other":"Only on Fridays"}}""",
            await request.TakeAnswerAsync(CancellationToken.None));
    }

    [Fact]
    public async Task SingleUnderscoreDistinguishesKnownSelectionCustomAndSkippedAnswer()
    {
        const string titled = """
            {"type":"string","title":"Database?","oneOf":[{"const":"pg","title":"Postgres"},{"const":"my","title":"MySQL"}]}
            """;
        var shape = Form(""" "q0": """ + titled + """ ,"q0_other": """ + Text);
        var custom = Assert.IsType<ProviderUserQuestion>(Parse(shape));
        Assert.Equal("q0", Assert.Single(custom.Questions).Id);
        Assert.True(custom.TryAnswer(new Dictionary<string, string> { ["q0"] = "Only on Fridays" }));
        Assert.Equal("""{"action":"accept","content":{"q0_other":"Only on Fridays"}}""",
            await custom.TakeAnswerAsync(CancellationToken.None));

        var selected = Assert.IsType<ProviderUserQuestion>(Parse(shape));
        Assert.True(selected.TryAnswer(new Dictionary<string, string> { ["q0"] = "Postgres" }));
        Assert.Equal("""{"action":"accept","content":{"q0":"pg"}}""",
            await selected.TakeAnswerAsync(CancellationToken.None));

        // A wire value that is not a visible selection key is custom text.
        // Conversely the known display label above always takes selection precedence.
        var rawValueTyped = Assert.IsType<ProviderUserQuestion>(Parse(shape));
        Assert.True(rawValueTyped.TryAnswer(new Dictionary<string, string> { ["q0"] = "pg" }));
        Assert.Equal("""{"action":"accept","content":{"q0_other":"pg"}}""",
            await rawValueTyped.TakeAnswerAsync(CancellationToken.None));

        var skipped = Assert.IsType<ProviderUserQuestion>(Parse(shape));
        Assert.False(skipped.TryAnswer(new Dictionary<string, string> { ["q0"] = "" }));
        Assert.True(skipped.IsPending);
        Assert.True(skipped.TryAnswer(new Dictionary<string, IReadOnlyList<string>> { ["q0"] = [] }));
        Assert.Equal("""{"action":"accept","content":{}}""", await skipped.TakeAnswerAsync(CancellationToken.None));
    }

    [Fact]
    public async Task MultiSelectKeepsCompanionIndependentAndWritesBothFields()
    {
        var request = Assert.IsType<ProviderUserQuestion>(Parse(Form("""
            "q0":{"type":"array","title":"Databases?","items":{"anyOf":[{"const":"Postgres"}]}},
            "q0__other":{"type":"string","title":"Other (type your own)"}
            """)));
        Assert.Equal(new[] { "q0", "q0__other" }, request.Questions.Select(question => question.Id));
        Assert.True(request.Questions[0].Multiple);
        Assert.False(request.Questions[0].AllowsOther);
        Assert.True(request.Questions[1].AllowsOther);
        Assert.True(request.CanAttachTo("q0__other")); // Existing independent field policy is unchanged.
        Assert.True(request.TryAnswer(new Dictionary<string, IReadOnlyList<string>>
        {
            ["q0"] = ["Postgres"], ["q0__other"] = ["SQLite"]
        }));
        Assert.Equal("""{"action":"accept","content":{"q0":["Postgres"],"q0__other":"SQLite"}}""",
            await request.TakeAnswerAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("required-choice", 2)]
    [InlineData("required-other", 2)]
    [InlineData("bounded-choice", 2)]
    [InlineData("bounded-other", 2)]
    [InlineData("default-choice", 2)]
    [InlineData("default-other", 2)]
    [InlineData("metadata-other", 2)]
    [InlineData("both-suffixes", 3)]
    [InlineData("shared-companion", 3)]
    [InlineData("duplicate-labels", 2)]
    [InlineData("constrained-option", 2)]
    [InlineData("duplicate-key", 2)]
    public void UnchangedSchemaShapesKeepTheirIndependentQuestions(string scenario, int count)
    {
        var choice = Choice;
        var other = Text;
        var extra = "";
        var required = "";
        switch (scenario)
        {
            case "required-choice": required = ""","required":["q0"]"""; break;
            case "required-other": required = ""","required":["q0__other"]"""; break;
            case "bounded-choice": choice = AddProperty(choice, ""","minLength":1"""); break;
            case "bounded-other": other = AddProperty(other, ""","maxLength":12"""); break;
            case "default-choice": choice = AddProperty(choice, ""","default":"Yes" """); break;
            case "default-other": other = AddProperty(other, ""","default":"Custom" """); break;
            case "metadata-other": other = AddProperty(other, ""","_meta":{"fixture":true} """); break;
            case "both-suffixes": extra = """ ,"q0_other": """ + Text; break;
            case "shared-companion": extra = """ ,"q0_": """ + Choice; break;
            case "duplicate-labels":
                choice = """{"type":"string","oneOf":[{"const":"a","title":"Same","description":"First"},{"const":"b","title":"Same","description":"Second"}]}""";
                break;
            case "constrained-option":
                choice = """{"type":"string","oneOf":[{"const":"a","title":"A","default":"a"},{"const":"b","title":"B"}]}""";
                break;
            case "duplicate-key":
                choice = """{"type":"string","oneOf":null,"oneOf":[{"const":"a","title":"A"},{"const":"b","title":"B"}]}""";
                break;
        }
        var request = Assert.IsType<ProviderUserQuestion>(Parse(Form(
            """ "q0": """ + choice + """ ,"q0__other": """ + other + extra, required)));
        Assert.Equal(count, request.Questions.Count);
        Assert.False(request.Questions.Single(q => q.Id == "q0").AllowsOther);
        Assert.True(request.Questions.Single(q => q.Id == "q0__other").AllowsOther);
        Assert.False(request.CanAttachTo("q0"));
    }

    [Fact]
    public void SensitiveAndUnsupportedUploadFormsStillFailClosed()
    {
        Assert.Null(Parse(Form(""" "q0": """ + Choice +
            """ ,"q0__other":{"type":"string","title":"Enter password"} """)));
        var shape = Form(""" "q0": """ + Choice + """ ,"q0__other": """ + Text +
            """ ,"upload":{"type":"array","title":"Upload","items":{"type":"_upload"}} """);
        using var json = JsonDocument.Parse(shape);
        Assert.Null(ProviderUserQuestion.ParseOpenCodeElicitation("companion", json.RootElement,
            "unused-fixture-root", out var unsupported));
        Assert.True(unsupported);
    }

    private static string AddProperty(string shape, string property) =>
        shape.TrimEnd()[..^1] + property + "}";

    private static string Form(string properties, string required = "") =>
        """ {"mode":"form","message":"Answer","requestedSchema":{"type":"object","properties":{ """ +
        properties + "}" + required + "}}";

    private static ProviderUserQuestion? Parse(string shape)
    {
        using var json = JsonDocument.Parse(shape);
        return ProviderUserQuestion.ParseOpenCodeElicitation("companion", json.RootElement, "unused-fixture-root");
    }
}
