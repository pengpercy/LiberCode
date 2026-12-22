using System.Globalization;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen DraftHeroProjectHeading.tsx:23–40,60–73 presentation, not the scratch-focus case.
    internal static void NativeResponsiveDraftProjectHeading()
    {
        const string reference = "ReferenceProject", body = "Keep this exact project draft across the window resize.";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("lc-responsive-draft-heading-");
        try
        {
            var database = Path.Combine(root.FullName, "desktop.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var reader = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            store.WriteSettings([("providers.enableUpdateChecks", "false"), ("providers.configured", "[]")]);
            var selection = new ModelSelection("draft-offline", ProviderDriverKind.Claude, "fixture", "");
            var referenceThread = Project("measured-reference", reference);
            var candidates = Enumerable.Range(1, 12).Select(i =>
            {
                var title = "Desktop " + new string('W', i * 2);
                return (Title: title, Thread: Project("measured-proj-" + i, title));
            }).ToArray();
            var baselineCount = reader.ListThreads().Count;
            var workspace = new MainWindowViewModel(store) { ActiveThread = referenceThread };
            var type = typeof(MainWindowViewModel);
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(workspace, new ProviderInstanceInfo[]
            {
                new(selection.InstanceId, selection.Driver, "Inert model", "", true, true,
                    [new(selection.ModelId, "Fixture model", selection.Driver, [], "")])
            });
            var window = new MainWindow { Width = 1920, Height = 1040, DataContext = workspace };
            try
            {
                window.Show(); window.Activate();
                var composer = window.FindControl<Composer>("ChatComposer")!;
                var editor = composer.FindControl<TextBox>("MessageInput")!;
                var hero = composer.FindControl<StackPanel>("DraftHero")!;
                var trigger = composer.FindControl<Button>("DraftProjectTrigger")!;
                WaitFor(() => window.IsActive && editor.IsEffectivelyVisible && workspace.ActiveThread?.ThreadId == referenceThread.ThreadId,
                    "the real native window owns a live composer before opening a start draft");
                StartDraft(referenceThread.ProjectId);
                WaitFor(() => hero.Bounds.Width > 0 && trigger.Content is string text && text.Contains(reference, StringComparison.Ordinal),
                    "the ordinary reference start exposes the same named project trigger");
                var template = ((string)trigger.Content!).Replace(reference, "{0}", StringComparison.Ordinal);
                var wide = hero.Bounds.Width;
                window.Width = 960;
                WaitFor(() => window.Bounds.Width < 1100 && hero.Bounds.Width > 0 && hero.Bounds.Width < wide - 24,
                    "the actual desktop viewport yields a meaningfully narrower hero lane");
                var narrow = hero.Bounds.Width;
                var chosen = candidates.Select(item =>
                {
                    var caption = string.Format(CultureInfo.CurrentCulture, template, item.Title);
                    return (item.Title, item.Thread, Caption: caption, Width: FullWidth(caption, trigger.FontSize));
                }).Where(item => item.Width > narrow + 8 && item.Width < wide - 8 &&
                    FullWidth(item.Title, 16) < narrow - 8)
                    .OrderByDescending(item => Math.Min(item.Width - narrow, wide - item.Width)).FirstOrDefault();
                Require(chosen.Thread is not null,
                    $"a native-measured fixture heading fits only the actual wider lane (wide={wide}, narrow={narrow})");
                window.Width = 1920;
                WaitFor(() => hero.Bounds.Width >= wide - 4, "the independent wide lane returned before opening the selected project");
                workspace.ActiveThread = chosen.Thread;
                WaitFor(() => workspace.ActiveThread?.ThreadId == chosen.Thread.ThreadId,
                    "the exact existing local reference for the selected long name is active");
                StartDraft(chosen.Thread.ProjectId);
                var draftOwner = workspace.DraftProject!;
                WaitFor(() => trigger.Content is string title && title == chosen.Caption &&
                        ProjectLabel() is { } label && label.Text == chosen.Caption && label.FontSize == trigger.FontSize,
                    "the wide start renders the complete localized question in the original project button");

                Require(editor.IsFocused && string.IsNullOrEmpty(editor.Text), "the centered start owns one empty real editor");
                window.KeyTextInput(body);
                RunTimerLoop();
                WaitFor(() => editor.Text == body && reader.ReadProjectComposerDraft(draftOwner.Id)?.Body == body,
                    "native input persists the exact named project's unsent draft");
                editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 9;
                WaitFor(OwnedDraft, "the original native editor has the exact body, caret and active project");
                window.Width = 960;
                WaitFor(() => window.Bounds.Width < 1100 && hero.Bounds.Width > 0 &&
                        hero.Bounds.Width < chosen.Width - 8 && FullWidth(chosen.Title, 16) < hero.Bounds.Width - 8 &&
                        OwnedDraft(),
                    "the measured full heading will not fit, the smaller project label will, and the original editor remains focused");
                Pump(120);
                Console.WriteLine("Native responsive draft hero preflight: exact localized heading fits wide, not narrow, and the same original draft owns focus.");
                Require(composer.FindControl<TextBlock>("CompactDraftProjectHeading") is { IsEffectivelyVisible: true } question &&
                        question.Text is ("要构建什么？" or "What should we build?") &&
                        ProjectLabel() is { } standalone && standalone.Text == chosen.Title && standalone.FontSize < trigger.FontSize,
                    "Responsive draft hero red: a non-fitting named heading needs a readable generic heading and the same smaller project trigger");
                Require(ReferenceEquals(trigger, composer.FindControl<Button>("DraftProjectTrigger")) && OwnedDraft() &&
                        AutomationProperties.GetName(trigger) == chosen.Caption,
                    "the compact title keeps the very same trigger, full accessible label and unchanged unsent editor");
                Click(window, trigger);
                WaitFor(() => trigger.ContextMenu?.IsOpen == true && workspace.DraftProject == draftOwner,
                    "one actual click on the compact trigger still opens its existing owned project menu");
                trigger.ContextMenu!.Close();
                Require(editor.Focus(), "the real editor resumes focus without changing the draft");
                window.Width = 1920;
                WaitFor(() => composer.FindControl<TextBlock>("CompactDraftProjectHeading") is { IsEffectivelyVisible: false } &&
                        ProjectLabel() is { } label && label.Text == chosen.Caption && label.FontSize == trigger.FontSize &&
                        OwnedDraft() && hero.Bounds.Width > chosen.Width + 8,
                    "the same native trigger returns inline after the lane is wide again");
                Require(ReferenceEquals(trigger, composer.FindControl<Button>("DraftProjectTrigger")) &&
                        reader.ReadProjectComposerDraft(referenceThread.ProjectId) is null &&
                        reader.ListThreads().Count == baselineCount && reader.ListThreads().All(thread => thread.Turns.Count == 0) &&
                        reader.ReadComposerQueue().Count == 0,
                    "layout and harmless existing menu invocation never retarget, create, send, queue or mutate another draft");
                Console.WriteLine("Native responsive draft hero accepted: same trigger and owned draft across wide, narrow, the existing project-menu click and return.");

                TextBlock? ProjectLabel() => trigger.GetVisualDescendants().OfType<TextBlock>()
                    .SingleOrDefault(label => label.IsEffectivelyVisible);
                bool OwnedDraft() => workspace.ActiveThread is null && workspace.IsNamedProjectDraft &&
                    ReferenceEquals(workspace.DraftProject, draftOwner) && editor.IsFocused &&
                    editor.Text == body && editor.CaretIndex == 9 && editor.SelectionStart == 9 && editor.SelectionEnd == 9 &&
                    reader.ReadProjectComposerDraft(draftOwner.Id)?.Body == body;
                double FullWidth(string text, double size) => Math.Ceiling(new FormattedText(text,
                    CultureInfo.CurrentCulture, trigger.FlowDirection,
                    new Typeface(trigger.FontFamily, trigger.FontStyle, trigger.FontWeight, trigger.FontStretch),
                    size, Brushes.Black).WidthIncludingTrailingWhitespace + trigger.Padding.Left + trigger.Padding.Right +
                    trigger.BorderThickness.Left + trigger.BorderThickness.Right);
                void StartDraft(string projectId)
                {
                    var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(Key.N, modifier, PhysicalKey.N, "n");
                    var picker = window.OwnedWindows.SingleOrDefault(child => child.IsVisible &&
                        child.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "PaletteSearchBox")) ?? window;
                    picker.KeyRelease(Key.N, modifier, PhysicalKey.N, "n");
                    ChooseNativeShortcutProject(window, workspace.Projects.Single(project => project.Id == projectId).Name);
                    WaitFor(() => workspace.IsNamedProjectDraft && workspace.DraftProject?.Id == projectId &&
                            workspace.ActiveThread is null && trigger.IsEffectivelyVisible && editor.IsFocused,
                        "the actual native new-conversation shortcut opens the exact registered project");
                }
            }
            finally
            {
                window.Close();
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, null);
            }

            ThreadRecord Project(string id, string name)
            {
                var thread = store.CreateThread(id, name, "Fixture", selection);
                store.WriteSetting("project.location:" + id, root.CreateSubdirectory(id).FullName);
                store.WriteSetting(ProjectConfiguration.SettingKey(id), new ProjectConfiguration { DefaultModel = selection }.Serialize());
                return thread;
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
