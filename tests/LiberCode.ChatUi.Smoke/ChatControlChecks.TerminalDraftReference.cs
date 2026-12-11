using System.Reflection;
using System.Text;
using Avalonia.Controls;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void TerminalDraftReference()
    {
        var folder = Directory.CreateTempSubdirectory("libercode-terminal-draft-reference-");
        try
        {
            var db = Path.Combine(folder.FullName, "workspace.sqlite");
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            const string selected = "Build 失败";
            var vt = typeof(MainWindowViewModel);
            var draftMethod = typeof(Composer).GetMethod("InsertTerminalDraftReference", hidden);
            Require(draftMethod is not null, "the native composer can insert a scoped terminal selection, not plain pasted text");
            var read = typeof(SqliteOrchestrationEngine).GetMethod("ReadTerminalDraftReferences")!;
            var selection = new ModelSelection("fixture", ProviderDriverKind.Claude, "fixture", "");
            string first, unrelated, withReference;
            using (var terminal = new TerminalTab("synthetic", "Build output", ""))
            using (var writer = new SqliteOrchestrationEngine(db))
            {
                first = writer.CreateThread("fixture", "Fixture", "First", selection).ThreadId;
                unrelated = writer.CreateThread("fixture", "Fixture", "Second", selection).ThreadId;
                writer.WriteSetting("project.location:fixture", folder.FullName);
                var workspace = new MainWindowViewModel(writer, staticPreview: false);
                try
                {
                    workspace.ActiveThread = writer.GetThread(first);
                    workspace.Terminals.Add(terminal);
                    var composer = new Composer { DataContext = workspace };
                    var input = composer.FindControl<TextBox>("MessageInput")!;
                    workspace.ComposerText = "Fix this next";
                    input.Text = workspace.ComposerText;
                    input.SelectionStart = 4;
                    input.SelectionEnd = 8;
                    terminal.ScreenBuffer.FeedText("unselected\r\n" + selected + "\r\nnot selected");
                    Require((bool)draftMethod!.Invoke(composer, [terminal, 1, 0, 1, 9, 0])!,
                        "only the explicitly selected terminal cells are captured");
                    withReference = workspace.ComposerText;
                    Require(withReference.StartsWith("Fix [Build output]", StringComparison.Ordinal) &&
                        withReference.EndsWith(" next", StringComparison.Ordinal) &&
                        withReference.Contains("t3-context://v1/terminal/", StringComparison.Ordinal),
                        "the original composer selection alone is replaced, not the surrounding words");
                }
                finally { vt.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []); }
            }

            using (var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db))
            {
                var restored = new MainWindowViewModel(reopened, staticPreview: false);
                try
                {
                    restored.ActiveThread = reopened.GetThread(first);
                    Require(restored.ComposerText == withReference, "a fresh workspace restores the exact authored reference");
                    var record = ((System.Collections.IEnumerable)read.Invoke(reopened, [first])!).Cast<object>().Single();
                    object? Field(string name) => record.GetType().GetProperty(name)!.GetValue(record);
                    Require(Equals(Field("LineStart"), 2) && Equals(Field("LineEnd"), 2) &&
                        Encoding.UTF8.GetBytes((string)Field("Text")!).SequenceEqual(Encoding.UTF8.GetBytes(selected)) &&
                        ((string)vt.GetMethod("ResolveTerminalDraftReferences", hidden)!.Invoke(restored, [withReference])!)
                            .Contains("> " + selected, StringComparison.Ordinal),
                        "the reopened reference keeps the exact line range and selected UTF-8 bytes");
                    reopened.WriteComposerDraft(unrelated, withReference);
                    Require(!((System.Collections.IEnumerable)read.Invoke(reopened, [unrelated])!).Cast<object>().Any(),
                        "copying the literal marker does not grant another conversation access to the payload");
                    restored.ComposerText = "Fix next";
                    vt.GetMethod("FlushComposerTextDraft", hidden)!.Invoke(restored, []);
                }
                finally { vt.GetMethod("CloseOrchestration", hidden)!.Invoke(restored, []); }
            }
            using var afterDelete = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            Require(afterDelete.ReadComposerDraft(first) == "Fix next" &&
                !((System.Collections.IEnumerable)read.Invoke(afterDelete, [first])!).Cast<object>().Any(),
                "removing the reference prunes the payload without resurrecting it after another restart");
            if (OperatingSystem.IsLinux() && File.Exists("/bin/false"))
            {
                var oversized = afterDelete.CreateThread("fixture", "Fixture", "Too much terminal output", selection);
                var raw = "Please inspect ";
                for (var i = 0; i < 8; i++)
                {
                    var id = Guid.NewGuid().ToString("N");
                    var marker = $"[Fixture](t3-context://v1/terminal/{id})";
                    var guard = typeof(SqliteOrchestrationEngine).GetMethod("ReadComposerDraftWriteGuard")!
                        .Invoke(afterDelete, [oversized.ThreadId])!;
                    raw += marker + " ";
                    Require((bool)typeof(SqliteOrchestrationEngine).GetMethod("TryInsertTerminalDraftReference")!
                        .Invoke(afterDelete, [oversized.ThreadId, guard, raw,
                            new ComposerTerminalReference(id, marker, 1, 1, new string('x', 16_384)), null,
                            Array.Empty<ComposerQueueAttachment>()])!,
                        "a real scoped terminal snapshot can be saved below its single-reference limit");
                }
                var workspace = new MainWindowViewModel(afterDelete);
                try
                {
                    var driver = new TerminalQuoteFixtureDriver(selection.Driver);
                    var router = (ProviderRouter)vt.GetField("_providerRouter", hidden)!.GetValue(workspace)!;
                    ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                        .GetField("_drivers", hidden)!.GetValue(router)!)[driver.Kind] = driver;
                    vt.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, new[] {
                        new ProviderInstanceInfo(selection.InstanceId, driver.Kind, "Offline fixture", "", true, true,
                            [new(selection.ModelId, "Fixture", driver.Kind, [], "")],
                            new ProviderConfiguration(BinaryPath: "/bin/false", HomePath: folder.FullName)) });
                    workspace.ActiveThread = null;
                    workspace.ActiveThread = afterDelete.GetThread(oversized.ThreadId);
                    Require(workspace.ComposerText == raw, "the author sees the short native draft markers");
                    var originalReferences = afterDelete.ReadTerminalDraftReferences(oversized.ThreadId);
                    Require(originalReferences.Count == 8, "the short draft carries eight durable source snapshots");
                    var send = workspace.SendPromptCommand.ExecuteAsync(null);
                    for (var tick = 0; tick < 100 && !send.IsCompleted; tick++) Pump(15);
                    Require(send.IsCompletedSuccessfully && workspace.ComposerText == raw && driver.Requests == 0 &&
                        (workspace.AttachmentFeedback.Contains("terminal output references", StringComparison.Ordinal) ||
                         workspace.AttachmentFeedback.Contains("终端输出", StringComparison.Ordinal)) &&
                        afterDelete.ReadComposerDraft(oversized.ThreadId) == raw &&
                        afterDelete.ReadTerminalDraftReferences(oversized.ThreadId).SequenceEqual(originalReferences),
                        "expanded terminal content over the shared prompt limit cannot send or consume the original draft");
                }
                finally { vt.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []); }
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    private sealed class TerminalQuoteFixtureDriver(ProviderDriverKind kind) : IStreamingProviderDriver
    {
        public ProviderDriverKind Kind => kind;
        public string DisplayName => "Offline terminal quote fixture";
        public int Requests { get; private set; }
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The terminal quote fixture never uses a real provider.");
        public async IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ++Requests;
            await Task.CompletedTask;
            yield return new(ProviderStreamEventKind.Completed, "Synthetic reply");
        }
    }
}
