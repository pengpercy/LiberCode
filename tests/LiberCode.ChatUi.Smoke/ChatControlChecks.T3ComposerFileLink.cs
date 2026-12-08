using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // T3 15a3ce8 packages/shared/src/composerTrigger.ts:49 / web ChatComposer.tsx:2239.
    private static void T3ComposerWorkspaceFileLinks()
    {
        var dir = Directory.CreateTempSubdirectory("libercode-t3-file-link-");
        string[] files = ["pages/posts/[id].tsx", "docs/My File (draft).md", "C#/Program.cs", "docs/not`link.md"];
        try
        {
            foreach (var path in files)
            {
                var full = Path.Combine(dir.FullName, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, "test fixture; not added as an attachment");
            }

            var engine = new InMemoryOrchestrationEngine();
            var thread = engine.CreateThread("fixture", "Fixture", "File link composition", Selection);
            var workspace = new MainWindowViewModel(engine, staticPreview: true);
            // The in-memory engine seeds a placeholder project for its existing
            // conversation. Give that exact registry row the fixture checkout.
            var registered = workspace.Projects.Single(project => project.Id == "fixture");
            workspace.Projects[workspace.Projects.IndexOf(registered)] = new("fixture", "Fixture", "Local", dir.FullName);
            workspace.ActiveThread = thread;
            var composer = new Composer { DataContext = workspace };
            var window = new Window { Width = 900, Height = 650, Content = composer };
            window.Show();
            try
            {
                Pump(120);
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                Test("id", files[0], "[&#91;id&#93;.tsx](pages/posts/%5Bid%5D.tsx)", "pages/posts/%5Bid%5D.tsx");
                Test("My", files[1], "[My File (draft).md](docs/My%20File%20%28draft%29.md)", "docs/My%20File%20%28draft%29.md");
                Test("Program", files[2], "[Program.cs](./C%23/Program.cs)", "./C%23/Program.cs");
                Test("not", files[3], "@docs/not`link.md", null);
                Require(engine.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "accepting a file suggestion edits only the current draft and never dispatches");
                Require(workspace.Attachments.Count == 0,
                    "file suggestion adds a Markdown reference, not a copied/uploaded attachment");

                void Test(string query, string path, string expectedLink, string? destination)
                {
                    Require(editor.Focus(), "focus the compiled composer input");
                    var prefix = "See @" + query;
                    editor.Text = prefix + "  now";
                    editor.CaretIndex = prefix.Length;
                    editor.SelectionStart = editor.SelectionEnd = prefix.Length;
                    for (var attempt = 0; attempt < 80 &&
                        !workspace.ComposerSuggestions.Any(row => row.Detail == path && row.IsSelected); attempt++) Pump(25);
                    Require(workspace.IsComposerMenuOpen &&
                        workspace.ComposerSuggestions.Any(row => row.Detail == path && row.IsSelected),
                        "native path inventory selects the local relative fixture: " + path);
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    Pump(125);
                    Require(workspace.ComposerText == $"See {expectedLink}  now",
                        "native Tab inserts exactly the expected representation without touching surrounding prose: " + path);
                    if (destination is not null)
                        Require(!workspace.IsComposerMenuOpen, "a Markdown file reference closes the native picker");
                    // The compatibility @path is still a literal trigger in
                    // the editor; preserve its existing popup behavior.
                    var hrefs = TranscriptMarkdown.LinkDestinations(workspace.ComposerText).ToArray();
                    Require(destination is null ? hrefs.Length == 0 : hrefs is [var href] && href == destination &&
                        MarkdownFileLinks.ResolveTarget(href, dir.FullName) == Path.Combine(dir.FullName, path),
                        "actual composer text is recognized by the shared reader and resolves the same fixture path");
                    var expectedCaret = "See ".Length + expectedLink.Length + (destination is null ? 0 : 1);
                    Require(editor.CaretIndex == expectedCaret, "native caret lands at the end of the inserted reference");
                }
            }
            finally { window.Close(); }
        }
        finally { dir.Delete(recursive: true); }
        Console.WriteLine("T3 file suggestions: native keyboard insertion, exact escaped Markdown, reader roundtrip, literal fallback.");
        T3NativeComposerInlineTokens();
        T3NativeComposerTrigger();
    }
}
