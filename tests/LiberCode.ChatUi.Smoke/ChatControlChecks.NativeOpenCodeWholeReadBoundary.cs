using System.Reflection;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // The frozen whole-file sample has three body lines. Preserve the
    // existing exact one-line maximum wrapper policy and its size refusal.
    internal static void NativeOpenCodeWholeReadBoundary()
    {
        const string path = "/repo/src/main.ts";
        const string prefix = "Read file " + path + ", lines 1-1\n1: ";
        var maximum = prefix + new string('a', TimelineToolOutput.MaximumCharacters - prefix.Length);
        var projector = typeof(ProviderStreamEvent).Assembly.GetType("LiberCode.Providers.OpenCodeServerTurn", true)!
            .GetMethod("ProjectToolActivity", BindingFlags.Static | BindingFlags.NonPublic)!;
        Require(Project(maximum).Detail == maximum && Project(maximum + "a").Detail is null &&
            Project(prefix + "ordinary").Detail == prefix + "ordinary",
            "previous one-line wrapped display survives exact maximum and overflow boundaries");
        const string empty = "Read file " + path + ", lines 1-1\n1:";
        const string later = "Read file " + path + ", lines 2-3\n2: x\n3: y";
        const string whole = "Read file " + path + ", lines 1-2\n1: x\n2: y";
        Require(Project(empty).Detail == empty && Project(later).Detail == later &&
            Project(whole).Detail == "x\ny" && Project("1: x\n2: y").Detail == "x\ny",
            "empty/explicit later-start and headerless existing policies remain exact while multirow one-based body is unnumbered");
        Console.WriteLine("native OpenCode whole read boundary accepted: exact one-line maximum retained, overflow refused, empty/later/headerless unchanged and multirow body unnumbered");

        ProviderStreamEvent Project(string wire)
        {
            var frame = JsonSerializer.SerializeToElement(new { id = "offline-whole-boundary", type = "tool", tool = "read",
                state = new { status = "completed", title = "read", input = new { filePath = path }, output = wire } });
            var original = frame.GetRawText();
            var result = (ProviderStreamEvent)projector.Invoke(null, [frame])!;
            Require(frame.GetRawText() == original && result.Kind == ProviderStreamEventKind.ToolCallCompleted &&
                result.ActivityId == "offline-whole-boundary" && result.ChangedFiles is null &&
                result.CommandExitCode is null && result.SearchDisplay is null,
                "exact native passive projection preserves original wire and no file/action metadata");
            return result;
        }
    }
}
