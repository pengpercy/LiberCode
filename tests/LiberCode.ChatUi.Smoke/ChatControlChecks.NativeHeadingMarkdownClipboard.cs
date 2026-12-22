using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static async Task NativeHeadingMarkdownClipboard()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-heading-clipboard";
        const string source = "### a #\n\nUnrelated paragraph.";
        const string plain = "a #";
        const string formatted = "### a \\#";
        var directory = Directory.CreateTempSubdirectory("libercode-heading-copy-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(directory.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, directory.FullName);
            var thread = store.CreateThread(project, "Fixture", "Heading", Selection);
            var turn = store.AppendTurn(thread.ThreadId, "Show a heading", source, Selection);
            store.WriteComposerDraft(thread.ThreadId, "Keep this draft");
            var workspace = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            var window = new MainWindow { Width = 1200, Height = 820, DataContext = workspace };
            window.Show();
            window.Activate();
            try
            {
                var timeline = window.FindControl<MessagesTimeline>("Timeline")!;
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated clipboard.");
                MarkdownBody? body = null;
                FindTextBlock? heading = null;
                WaitFor(() =>
                {
                    body = timeline.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(
                        x => x.IsEffectivelyVisible && x.SourceText == source && x.Turn?.Record.TurnId == turn.TurnId);
                    heading = body?.GetVisualDescendants().OfType<FindTextBlock>().SingleOrDefault(x =>
                        x.IsEffectivelyVisible && x.Bounds is { Width: > 0, Height: > 0 } && (x.Text ?? x.Inlines?.Text) == plain);
                    return heading is not null;
                }, "real completed assistant reply mounts its exact heading and separate paragraph");
                await clipboard.SetTextAsync("unchanged heading clipboard");
                Select(3);
                Require(heading!.IsFocused && heading.SelectedText == plain, "actual drag selects exactly the entire visible heading");
                var chord = Application.Current!.PlatformSettings!.HotkeyConfiguration.Copy.First(g => g.Key == Key.C);
                var modifier = chord.KeyModifiers == KeyModifiers.Meta ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.C, modifier, PhysicalKey.C, null);
                window.KeyRelease(Key.C, modifier, PhysicalKey.C, null);
                Pump(100);
                Require(await clipboard.TryGetTextAsync() == plain, "ordinary native Copy stays plain and omits heading syntax");
                await clipboard.SetTextAsync("unchanged heading clipboard");
                var menu = OpenMenu(1);
                Require(await clipboard.TryGetTextAsync() == "unchanged heading clipboard", "simply opening the native menu never copies anything");
                Console.WriteLine("Native heading clipboard preflight: real completed reply, whole heading selected, ordinary copy is plain.");
                var copy = menu.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "CopyAssistantHeadingMarkdown");
                Require(copy is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "W1188 red: whole owned assistant heading needs native copy as Markdown");
                WaitFor(() => copy!.Bounds is { Width: > 0, Height: > 0 } && copy.IsEffectivelyVisible,
                    "actual named heading action is laid out inside the native popup");
                Activate(copy!);
                WaitFor(() => !menu.IsOpen, "explicit native copy dismisses the active menu");
                Pump(90);
                Require(await clipboard.TryGetTextAsync() == formatted, "exact native Copy as Markdown retains heading level and escapes literal closing hash");
                await clipboard.SetTextAsync("partial heading untouched");
                Select(1);
                Require(heading.SelectedText == "a", "a real partial selection has a different ordinary caption");
                var partial = OpenMenu(0);
                Require(!partial.Items.OfType<MenuItem>().Any(i => i.Name == "CopyAssistantHeadingMarkdown" && i.IsEffectivelyEnabled) &&
                    await clipboard.TryGetTextAsync() == "partial heading untouched",
                    "partial heading cannot access the full heading copy or write clipboard");
                Require(store.GetThread(thread.ThreadId)!.Turns.Single().AssistantMarkdown == source &&
                    store.ReadComposerDraft(thread.ThreadId) == "Keep this draft" && store.ReadComposerQueue().Count == 0,
                    "clipboard operations leave source, ordinary draft and queue intact");
                Console.WriteLine("Native heading clipboard accepted: explicit Markdown, ordinary plain copy, no partial copy.");

                void Select(int end)
                {
                    var start = At(0);
                    var finish = At(end);
                    window.MouseMove(start);
                    window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
                    window.MouseMove(finish, RawInputModifiers.LeftMouseButton);
                    window.MouseUp(finish, MouseButton.Left, RawInputModifiers.None);
                    Pump(120);
                }

                ContextMenu OpenMenu(int offset)
                {
                    var point = At(offset);
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Right);
                    window.MouseUp(point, MouseButton.Right);
                    ContextMenu? menu = null;
                    WaitFor(() => (menu = window.OpenedPopups.Select(p => p.Child).OfType<ContextMenu>()
                        .SingleOrDefault(x => x.IsOpen)) is not null, "actual heading selection menu opens at the native hit point");
                    return menu!;
                }

                Point At(int offset)
                {
                    var cell = heading!.TextLayout.HitTestTextPosition(offset);
                    return heading.TranslatePoint(new Point(heading.Padding.Left + cell.Left + (offset == 0 ? .75 : -.25),
                        heading.Padding.Top + cell.Center.Y), window) ?? throw new InvalidOperationException("Heading detached.");
                }

                static void Activate(MenuItem item)
                {
                    var target = TopLevel.GetTopLevel(item) ?? throw new InvalidOperationException("No real menu popup.");
                    var pos = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), target)
                        ?? throw new InvalidOperationException("Menu item has no native hit point.");
                    target.MouseMove(pos);
                    target.MouseDown(pos, MouseButton.Left);
                    target.MouseUp(pos, MouseButton.Left);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
