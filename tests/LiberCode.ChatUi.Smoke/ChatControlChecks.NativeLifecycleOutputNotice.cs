using System.Reflection;
using Avalonia.Controls;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeLifecycleOutputNotice()
    {
        Require(OperatingSystem.IsLinux() && ProjectLifecycleProcess.IsSupported,
            "native lifecycle notice needs the real Linux project process launcher");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string projectId = "native-lifecycle-output-fixture";
        const string outputMarker = "retained-colored";
        var fixture = Directory.CreateTempSubdirectory("libercode-native-lifecycle-output-");
        var engine = new InMemoryOrchestrationEngine();
        var thread = engine.CreateThread(projectId, "Fixture", "Lifecycle output", Selection);
        var model = new MainWindowViewModel(engine);
        typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(model.Settings, null);
        var canvas = new TerminalCanvas();
        var window = new Window { Width = 900, Height = 420, Content = canvas };
        try
        {
            // No user profile/checkout/script. The private route seam supplies
            // a synthetic captured checkout and calls the real guarded VM path.
            // The process writes a valid red cell then an unterminated OSC;
            // the byte cap falls inside OSC data, never its terminating sequence.
            var action = new ProjectAction("notice", "Notice fixture",
                "printf '\\033[31m%s\\033]2;%s' '" + outputMarker + "' '" + new string('x', 20_000) + "'; exit 17",
                RunOnSettle: true);
            var config = new ProjectConfiguration
            {
                OverridesActions = true,
                Actions = [action],
                ActionApprovals = new Dictionary<string, string>
                {
                    [action.Id] = ProjectLifecycleConsent.Fingerprint(action, projectId, fixture.FullName)
                }
            };
            var project = new ProjectOption(projectId, "Fixture", "Local", fixture.FullName, configuration: config);
            // VM startup already projects a row for the engine-owned thread.
            // Replace that unconfigured fixture row; never shadow it with a duplicate.
            var seeded = model.Projects.Single(entry => entry.Id == projectId);
            model.Projects[model.Projects.IndexOf(seeded)] = project;
            var states = (IDictionary<string, ThreadUiState>)typeof(MainWindowViewModel)
                .GetField("_threadUiStates", hidden)!.GetValue(model)!;
            states[thread.ThreadId] = new(false, false, false, null, true, null, "fixture", fixture.FullName);
            model.ActiveThread = thread;
            var route = new ProjectActionRoute(projectId, thread.ThreadId, fixture.FullName, null);
            Require(ReferenceEquals(model.Projects.Single(entry => entry.Id == projectId), project) &&
                states[thread.ThreadId].WorktreePath == route.Checkout &&
                ProjectLifecycleConsent.IsApproved(project.Configuration, action, projectId, route.Checkout) &&
                (bool)typeof(MainWindowViewModel).GetMethod("LifecycleActionIsCurrent", hidden)!
                    .Invoke(model, [route, action])!,
                "the exact local project, captured checkout and configuration pass the real lifecycle guard");
            window.Show();
            window.Activate();
            var ownedRun = (Task)typeof(MainWindowViewModel)
                .GetMethod("RunProjectLifecycleActionAsync", hidden)!.Invoke(model, [project, route, action, false])!;
            Require(model.Terminals.Count == 1, "the guarded app route owns exactly one lifecycle terminal");
            var terminal = model.Terminals.Single();
            canvas.Session = terminal;
            WaitFor(() => canvas.IsEffectivelyVisible && canvas.Bounds.Width > 0 && ownedRun.IsCompleted,
                "the actual guarded lifecycle command finished under the mounted terminal");
            ownedRun.GetAwaiter().GetResult();
            var rows = terminal.ScreenBuffer.GetSnapshot(0).Lines;
            // A wide glyph occupies one text cell and one visual padding
            // cell; do not mistake the latter for a literal space in Chinese.
            var visible = rows.Select(row => new string(row.Where(cell =>
                    (cell.Flags & TerminalCellFlags.WideContinuation) == 0).Select(cell => cell.Char).ToArray()).TrimEnd())
                .ToArray();
            var outputIndex = Array.IndexOf(visible, outputMarker);
            var noticeIndex = Array.FindIndex(visible, text => text is "Standard output was truncated." or "标准输出已截断。");
            var exitIndex = Array.FindIndex(visible, text => text is "Shell exited with code 17." or "终端已退出（退出码 17）。");
            var screenState = System.Text.Json.JsonSerializer.Serialize(visible.Where(text => text.Length > 0)
                .Take(12).Select(text => text[..Math.Min(100, text.Length)]).ToArray());
            var retainedColor = outputIndex >= 0 ? rows[outputIndex][0].Fg.ToString("x8") : "none";
            var noticeColor = noticeIndex >= 0 ? rows[noticeIndex][0].Fg.ToString("x8") : "none";
            var published = terminal.Output;
            var boundedTranscript = System.Text.Json.JsonSerializer.Serialize(published[..Math.Min(240, published.Length)]);
            var diagnostic = $"W1082 mounted diagnostic: same={ReferenceEquals(canvas.Session, terminal)} output={outputIndex} notice={noticeIndex} exit={exitIndex} colors={retainedColor}/{noticeColor} titleLength={terminal.ScreenBuffer.Title.Length} rows={screenState} transcript={boundedTranscript}";
            Require(ReferenceEquals(canvas.Session, terminal) && outputIndex >= 0 && noticeIndex > outputIndex &&
                exitIndex == noticeIndex + 1 && rows[outputIndex][0].Fg == 0x01000001u && rows[noticeIndex][0].Fg == 0u &&
                terminal.ScreenBuffer.Title.Length == 0 &&
                !visible.Any(text => text is "Standard error was truncated." or "错误输出已截断。"),
                "the mounted terminal preserves colored output, aborts incomplete OSC without a title change, then shows only stdout truncation and the real exit. " + diagnostic);
            Console.WriteLine("W1082 native lifecycle: real process output, stdout notice and exit 17 reach the mounted terminal after an incomplete OSC.");
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(model, null);
            fixture.Delete(recursive: true);
        }
    }
}
