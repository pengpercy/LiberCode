using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeClosedSideChat(bool checkShortcutDenial = false)
    {
        // closedViewStore.test.ts:47: local side identities on rehydration, not a browser profile migration.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string key = "desktop.closed-inspector-tab";
        const string draft = "keep the parent draft";
        const string reply = "unsent side reply";
        const string answer = "Only the correct child has this answer.";
        var root = Directory.CreateTempSubdirectory("lc-closed-side-");
        try
        {
            var db = Path.Combine(root.FullName, "fixture.sqlite");
            using var seed = new SqliteOrchestrationEngine(db);
            seed.WriteSetting("project.location:local", root.CreateSubdirectory("checkout").FullName);
            var parent = seed.CreateThread("local", "Fixture", "Parent", Selection);
            var peer = seed.CreateThread("local", "Fixture", "Peer", Selection);
            var side = seed.CreateLocalSideChat(parent.ThreadId, parent.ProjectId, "Same title", Selection,
                parent.RuntimeMode, parent.InteractionMode)!;
            var foreign = seed.CreateLocalSideChat(peer.ThreadId, peer.ProjectId, side.Title, Selection,
                peer.RuntimeMode, peer.InteractionMode)!;
            seed.AppendTurn(side.ThreadId, "Question", answer, Selection);
            seed.AppendTurn(peer.ThreadId, "Peer question", "Peer parent answer", Selection);
            seed.AppendTurn(foreign.ThreadId, "Peer question", "Peer side answer", Selection);
            seed.AppendTurn(parent.ThreadId, "References", NativeThreadLinks.FormatLocal(side.ThreadId, side.Title)! +
                "  \n" + NativeThreadLinks.FormatLocal(peer.ThreadId, peer.Title)!, Selection);
            seed.WriteComposerDraft(parent.ThreadId, draft);
            var pair = $"{parent.ThreadId}\t{side.ThreadId}";
            var other = $"{peer.ThreadId}\t{foreign.ThreadId}";
            seed.WriteSetting(key, other);
            var browser = new List<Uri>();
            var histories = History();
            foreach (var restart in new[] { false, true })
            {
                using var store = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                var vm = new MainWindowViewModel(store);
                typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
                vm.ActiveThread = vm.Threads.Single(row => row.ThreadId == parent.ThreadId);
                vm.IsRightPanelOpen = restart;
                var main = new MainWindow { Width = 1380, Height = 850, DataContext = vm };
                ChatBrowserLink.SetLauncher(main, browser.Add);
                main.Show();
                try
                {
                    WaitFor(() => vm.ComposerText == draft && Link() is not null && Link(peer.Title) is not null, "the real parent and reference mounted");
                    Pump(180);
                    if (!restart)
                    {
                        Click(main, Link()!);
                        WaitFor(Visible, "the parent reference opened the actual side reply");
                        Require(Editor().Focus(), "focus the side draft");
                        main.KeyTextInput(reply);
                        Pump(100);
                        Require(vm.SideReply == reply, "side draft exists before closing");
                        Click(main, ActionButton(vm.CloseSideChatTabCommand));
                        Require(!vm.IsRightPanelOpen && vm.InspectorTabs.Count == 0, "the side close button removed its only tab");
                        Require(vm.CanReopenClosedInspectorTab && seed.ReadSetting(key) == pair + "\n" + other,
                            "Closing a local side chat must remember its exact parent and child without content.");
                        Click(main, ActionButton(vm.ToggleRightPanelCommand));
                    }
                    else Require(vm.SideThread is null, "a new workspace did not implicitly open a side conversation");

                    Reopen();
                    WaitFor(Visible, "the launcher restored the exact child, not the parent or a namesake");
                    Require(vm.ActiveThread?.ThreadId == parent.ThreadId && vm.ComposerText == draft &&
                        (restart || vm.SideReply == reply && Editor().Text == reply) &&
                        !vm.CanReopenClosedInspectorTab && seed.ReadSetting(key) == other,
                        "restore preserved drafts and consumed only this owner's entry, dropping malformed metadata");

                    var chip = main.GetVisualDescendants().OfType<Border>().Single(item =>
                        item.Classes.Contains("inspectorTabChip") && item.DataContext is InspectorTab { Id: "Side Thread" });
                    main.MouseMove(Center(chip, main));
                    Pump(120);
                    Click(main, chip.GetVisualDescendants().OfType<Button>().Single(b =>
                        b.IsEffectivelyVisible && b.Classes.Contains("tabCloseBtn")));
                    Require(!vm.IsRightPanelOpen && seed.ReadSetting(key) == pair + "\n" + other,
                        "the tab strip closes through the same identity-preserving path");
                    Click(main, ActionButton(vm.ToggleRightPanelCommand));
                    if (!restart)
                    {
                        Require(vm.SideReply == reply && vm.IsInspectorGuide && vm.IsRightPanelOpen,
                            "A owns the unsent side reply and an already mounted empty inspector");
                        Click(main, Link(peer.Title)!);
                        WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId && vm.SideThread is null &&
                            vm.SideReply.Length == 0 && vm.IsRightPanelOpen && vm.IsInspectorGuide,
                            "the peer link actually switched the main conversation and released A's side state");
                        Reopen();
                        WaitFor(() => vm.IsSideThreadTab && vm.SideThread?.ThreadId == foreign.ThreadId &&
                            main.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                                body.IsEffectivelyVisible && body.SourceText == "Peer side answer"),
                            "B's launcher must reflect the new owner after A's side draft was cleared");
                        Require(vm.SideReply.Length == 0 && seed.ReadSetting(key) == pair,
                            "B never borrows A's reply or consumes A's closed side entry");
                    }
                    else
                    {
                        var stale = pair + "\n" + other + $"\n{parent.ThreadId}\tDiff";
                        seed.WriteSetting(key, stale);
                        var path = Path.Combine(root.FullName, "checkout", "edit.txt");
                        const string original = "preserve these bytes";
                        File.WriteAllText(path, original);
                        var initial = File.ReadAllBytes(path);
                        var inspector = main.FindControl<RightPanelTabs>("Inspector")!;
                        var offer = inspector.FindControl<Button>("ReopenClosedInspectorTabButton")!;
                        var editor = inspector.FindControl<TextBox>("InspectorTextEditor")!;
                        vm.OpenFileInRightPanelCommand.Execute(new InlineFileReference("edit.txt", path, null, "", ""));
                        var edit = inspector.FindControl<Button>("EditInspectorText")!;
                        WaitFor(() => vm.IsFilesTab && vm.CanStartInspectorTextEdit && offer.IsVisible &&
                            edit.IsEffectivelyVisible && edit.Bounds.Width > 0,
                            "the mounted reopen binding offers the latest side before editing");
                        Click(main, edit);
                        WaitFor(() => editor.IsEffectivelyVisible && editor.Text == original,
                            "the native Files editor loaded the real temporary source");
                        seed.WriteThreadUiStates([new(side.ThreadId, new(false, false, true, null, true, null, null, null))]);
                        var blocked = !offer.IsVisible && !vm.CanReopenClosedInspectorTab;
                        Require(editor.Focus(), "focus the actual edited file");
                        editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = 0;
                        main.KeyTextInput("unsaved ");
                        WaitFor(() => editor.Text == "unsaved " + original && vm.InspectorTextDraft == editor.Text,
                            "real unsaved native text reached the Files draft");
                        // Model a queued command arriving after the bound launcher disappeared.
                        // Stay on this dispatcher turn so the ordinary 500ms autosave cannot intervene.
                        vm.ReopenClosedInspectorTabCommand.Execute(null);
                        Require(blocked && vm.IsFilesTab && vm.IsInspectorTextEditing && !vm.IsSavingInspectorText &&
                            editor.Text == "unsaved " + original && vm.InspectorTextDraft == editor.Text &&
                            File.ReadAllBytes(path).SequenceEqual(initial) && seed.ReadSetting(key) == stale,
                            "a late reopen cannot flush the editor, consume history, or switch to an older Diff");
                        Click(main, inspector.FindControl<Button>("CancelInspectorTextEdit")!);
                        WaitFor(() => !vm.IsInspectorTextEditing && offer.IsVisible, "user cancel restores the offer");
                        if (checkShortcutDenial)
                        {
                            main.Activate();
                            var composer = main.FindControl<Composer>("ChatComposer")!;
                            var input = composer.FindControl<TextBox>("MessageInput")!;
                            var closedSide = vm.SideThread;
                            bool SideIsNotShown() => !main.GetVisualDescendants().OfType<Grid>()
                                .Any(grid => grid.Name == "SideChat" && grid.IsEffectivelyVisible);
                            Require((input.IsFocused || input.Focus()) && main.IsActive &&
                                closedSide?.ThreadId == side.ThreadId && SideIsNotShown() &&
                                vm.Threads.Any(row => row.ThreadId == side.ThreadId) &&
                                !seed.CanRevealLocalSideChat(parent.ThreadId, parent.ProjectId, side.ThreadId),
                                "the stale child is still locally offered but authoritatively denied");
                            PressShortcut();
                            Require(vm.InspectorTabs.Single().Id == "Files" && vm.IsFilesTab &&
                                ReferenceEquals(vm.SideThread, closedSide) && SideIsNotShown() &&
                                vm.ActiveThread?.ThreadId == parent.ThreadId && seed.ReadSetting(key) == stale,
                                "the first physical press denies the stale child without consuming or opening any alternate panel");
                            Console.WriteLine("W1129 native preflight: actual shortcut refused the exact stale archived child without consuming history.");
                            PressShortcut();
                            if (vm.IsFilesTab && seed.ReadSetting(key) == stale)
                                Console.WriteLine("W1129 native old outcome: second physical shortcut was trapped behind the same denied side.");
                            Require(vm.IsDiffTab && vm.InspectorTabs.Select(tab => tab.Id).SequenceEqual(["Files", "Diff"]) &&
                                ReferenceEquals(vm.SideThread, closedSide) && SideIsNotShown() &&
                                seed.ReadSetting(key) == other && vm.ComposerText == draft &&
                                File.ReadAllBytes(path).SequenceEqual(initial),
                                "W1129 red: only a second physical shortcut should recover the older Changes tab after a definitively denied child.");
                            Console.WriteLine("W1129 native stale side shortcut: first denied, second restored Changes, peer history intact.");

                            void PressShortcut()
                            {
                                const RawInputModifiers mods = RawInputModifiers.Control | RawInputModifiers.Shift;
                                main.KeyPress(Key.T, mods, PhysicalKey.T, "T");
                                Require(typeof(MainWindow).GetField("_inspectorReopenKey", hidden)?.GetValue(main) is not null,
                                    "the real window handled the physical reopen downstroke");
                                main.KeyRelease(Key.T, mods, PhysicalKey.T, "T");
                                Pump(180);
                                Require(typeof(MainWindow).GetField("_inspectorReopenKey", hidden)?.GetValue(main) is null,
                                    "the window releases the held physical key before the next deliberate press");
                            }
                        }
                        else
                        {
                            ReopenFromMenu();
                            Require(vm.InspectorTabs.Single().Id == "Files" && vm.IsFilesTab &&
                                vm.ActiveThread?.ThreadId == parent.ThreadId && seed.ReadSetting(key) == stale,
                                "a concurrent archive denies the first explicit reveal without consuming or opening Diff");
                            ReopenFromMenu();
                            Require(vm.IsDiffTab && vm.InspectorTabs.Select(tab => tab.Id).SequenceEqual(["Files", "Diff"]) &&
                                seed.ReadSetting(key) == other && vm.ComposerText == draft && File.ReadAllBytes(path).SequenceEqual(initial),
                                "only a second explicit click can open the older Diff after a denied child");
                        }

                        void ReopenFromMenu()
                        {
                            var add = main.FindControl<Button>("AddPanelButton")!;
                            Click(main, add, 230);
                            var menu = (Flyout)add.Flyout!;
                            var reopen = ((StackPanel)menu.Content!).Children.OfType<Button>().Single(b => b.Tag is "ReopenClosed");
                            Require(menu.IsOpen && reopen.IsEffectivelyVisible && reopen.Focus(), "the Add menu offers reopen");
                            var popup = TopLevel.GetTopLevel(reopen)!;
                            popup.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                            popup.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
                            Pump(210);
                            Require(!menu.IsOpen, "the actual reopen menu item handled the press");
                        }
                    }
                }
                finally
                {
                    main.Close();
                    typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
                }

                if (!restart)
                    seed.WriteSetting(key, $"{parent.ThreadId}\t{foreign.ThreadId}\n{parent.ThreadId}\tPreview\n" +
                        $"{pair}\tprivate.example\n{pair}\n{other}\n{pair}");

                Button? Link(string? title = null) => main.GetVisualDescendants().OfType<Button>().SingleOrDefault(item =>
                    item.Name == "NativeThreadLink" && item.IsEffectivelyVisible && item.IsEffectivelyEnabled &&
                    AutomationProperties.GetName(item) == (title ?? side.Title) && item.Bounds.Width > 0);
                Button ActionButton(object command) => main.GetVisualDescendants().OfType<Button>().Single(item =>
                    item.IsEffectivelyVisible && ReferenceEquals(item.Command, command));
                TextBox Editor() => main.GetVisualDescendants().OfType<TextBox>().Single(box =>
                    box.Name == "SideReplyInput" && box.IsEffectivelyVisible);
                bool Visible() => vm.IsSideThreadTab && vm.SideThread?.ThreadId == side.ThreadId &&
                    main.GetVisualDescendants().OfType<Grid>().Any(grid => grid.Name == "SideChat" && grid.IsEffectivelyVisible &&
                        grid.GetVisualDescendants().OfType<MarkdownBody>().Any(body => body.IsEffectivelyVisible && body.SourceText == answer));
                void Reopen()
                {
                    var button = main.FindControl<RightPanelTabs>("Inspector")!.FindControl<Button>("ReopenClosedInspectorTabButton")!;
                    WaitFor(() => button.IsEffectivelyVisible && button.Bounds.Width > 0, "the native launcher offers reopen");
                    var clicked = false;
                    button.AddHandler(Button.ClickEvent, (_, _) => clicked = true, handledEventsToo: true);
                    Click(main, button, 210);
                    Require(clicked, "the actual reopen button received the click");
                }
            }
            Require(seed.ReadComposerDraft(parent.ThreadId) == draft && History().SequenceEqual(histories) &&
                seed.ReadComposerQueue().Count == 0 && browser.Count == 0, "no external navigation, new conversation, send or queue mutation");

            string[] History() => seed.ListThreads().OrderBy(row => row.ThreadId, StringComparer.Ordinal)
                .Select(row => row.ThreadId + ":" + string.Join(",", row.Turns.Select(turn =>
                    $"{turn.TurnId}:{turn.UserMessage}:{turn.AssistantMarkdown}"))).ToArray();
        }
        finally { root.Delete(recursive: true); }
    }
}
