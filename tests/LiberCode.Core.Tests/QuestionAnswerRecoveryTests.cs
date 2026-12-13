using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class QuestionAnswerRecoveryTests
{
    [Fact]
    public async Task HeldFilesStayInTheRequestQuotaAndReturnOnlyToTheirOwnQuestion()
    {
        var root = Directory.CreateTempSubdirectory("lc-answer-quota-");
        try
        {
            var question = Parse(root.FullName);
            var peer = Parse(root.FullName);
            var held = await Add(question, "0", "held.png");
            await Add(question, "1", "other-1.png");
            await Add(question, "1", "other-2.png");
            await Add(question, "1", "other-3.png");
            var separate = await Add(peer, "0", "independent.png");
            var untouched = question.AttachmentsFor("1").ToArray();
            Assert.True(question.TrySetQuestionAttachmentsAside("0", aside: true));
            Assert.Empty(question.AttachmentsFor("0"));
            Assert.Equal(untouched, question.AttachmentsFor("1"));
            Assert.False(question.RemoveAttachment("0", held.Id));
            Assert.False(peer.TrySetQuestionAttachmentsAside("0", aside: false));
            using var overflow = new MemoryStream("not admitted"u8.ToArray());
            Assert.Null(await question.ImportAttachmentAsync("1", "fifth.png", overflow, CancellationToken.None));
            Assert.Equal(0, overflow.Position);
            Assert.False(question.TryAnswer(new Dictionary<string, string> { ["0"] = "Preset" }));
            Assert.True(question.TrySetQuestionAttachmentsAside("0", aside: false));
            Assert.Equal(held, Assert.Single(question.AttachmentsFor("0")));
            Assert.Equal(untouched, question.AttachmentsFor("1"));
            Assert.True(question.TrySetQuestionAttachmentsAside("0", aside: true));
            Assert.True(question.TryCancel());
            Assert.False(question.TrySetQuestionAttachmentsAside("0", aside: false));
            Assert.Equal(separate, Assert.Single(peer.AttachmentsFor("0")));
            Assert.Single(Directory.EnumerateFiles(root.FullName, "*", SearchOption.AllDirectories));
            Assert.True(peer.TryCancel());
            Assert.Empty(Directory.EnumerateFiles(root.FullName, "*", SearchOption.AllDirectories));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task SelectedPresetOmitsOnlyTheDisplacedFiles()
    {
        var root = Directory.CreateTempSubdirectory("lc-answer-preset-");
        try
        {
            var question = Parse(root.FullName);
            await Add(question, "0", "held.png");
            await Add(question, "1", "active.png");
            Assert.True(question.TrySetQuestionAttachmentsAside("0", aside: true));
            Assert.True(question.TryAnswer(new Dictionary<string, string> { ["0"] = "Preset", ["1"] = "Use this" }));
            var answer = await question.TakeAnswerAsync(CancellationToken.None);
            using var json = JsonDocument.Parse(Assert.IsType<string>(answer));
            var answers = json.RootElement.GetProperty("answers");
            Assert.Equal("Preset", Assert.Single(answers[0].EnumerateArray()).GetString());
            Assert.Equal("Use this", answers[1][0].GetString());
            Assert.Contains("active.png", answers[1][1].GetString());
            Assert.False(question.TrySetQuestionAttachmentsAside("0", aside: false));
            Assert.Single(Directory.EnumerateFiles(root.FullName, "*", SearchOption.AllDirectories));
            question.Retire();
            Assert.Empty(Directory.EnumerateFiles(root.FullName, "*", SearchOption.AllDirectories));
        }
        finally { root.Delete(recursive: true); }
    }

    private static ProviderUserQuestion Parse(string root)
    {
        using var json = JsonDocument.Parse("""
            {"questions":[
                {"header":"First","question":"Pick one","options":[{"label":"Preset","description":"One"}],"custom":true},
                {"header":"Second","question":"Another","options":[],"custom":true}
            ]}
            """);
        Assert.True(ProviderUserQuestion.TryParseOpenCode("same-request-id", json.RootElement, out var request, root));
        return Assert.IsType<ProviderUserQuestion>(request);
    }

    private static async Task<ProviderQuestionAttachment> Add(ProviderUserQuestion question, string id, string name)
    {
        using var data = new MemoryStream("synthetic attachment"u8.ToArray());
        return Assert.IsType<ProviderQuestionAttachment>(
            await question.ImportAttachmentAsync(id, name, data, CancellationToken.None));
    }
}
