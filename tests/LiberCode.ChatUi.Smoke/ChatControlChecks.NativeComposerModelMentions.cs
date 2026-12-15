using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen composerModelMentions.test.ts:38–64 plus the actual @ menu and insertion.
    internal static void NativeComposerModelMentions()
    {
        var root = Directory.CreateTempSubdirectory("libercode-model-mentions-");
        try
        {
            foreach (var file in new[] { "gpt.md", "pus.md", "yz.md", "extended.md" })
                File.WriteAllText(Path.Combine(root.FullName, file), "fixture");

            var engine = new InMemoryOrchestrationEngine();
            var reply = new ModelSelection("traex", ProviderDriverKind.Codex, "gpt", "default");
            var thread = engine.CreateThread("fixture", "Fixture", "Mentions", reply);
            var vm = new MainWindowViewModel(engine, staticPreview: true);
            var projectIndex = vm.Projects.IndexOf(vm.Projects.Single(p => p.Id == "fixture"));
            vm.ActiveThread = null;
            vm.Projects[projectIndex] = new("fixture", "Fixture", "local", root.FullName,
                configuration: new() { DisabledProviderInstances = ["blocked"] });
            var codex = ProviderDriverKind.Codex;
            var open = ProviderDriverKind.OpenCode;
            ProviderInstanceInfo[] catalog =
            [
                new("traex", codex, "Traex", "", true, true, [new("gpt", "GPT-6.1", codex, [], "")]),
                new("opencode", open, "OpenCode", "", true, true,
                    [new("traex-gpt", "GPT-6.1", open, [], "", SubProvider: "Traex"),
                     new("opus", "Claude Opus 5.5", open, [], "", SubProvider: "Anthropic"),
                     new("retired", "GPT legacy", open, [], "", IsLegacy: true),
                     new("bad slug", "GPT invalid", open, [], "")]),
                new("claude", ProviderDriverKind.Claude, "Claude", "", true, true,
                    [new("opus", "Claude Opus 5.5", ProviderDriverKind.Claude, [], ""),
                     new("claude-sonnet-4-6[1m]", "Extended context", ProviderDriverKind.Claude, [], "")]),
                new("pi", ProviderDriverKind.Pi, "Pi", "", true, true,
                    [new("cafe", "Café Pro", ProviderDriverKind.Pi, [], ""),
                     new("xyz", "X\u0308yz", ProviderDriverKind.Pi, [], "")]),
                new("blocked", codex, "Blocked by project", "", true, true, [new("gpt", "GPT-6.1", codex, [], "")]),
                new("disabled", codex, "Unavailable", "", false, false, [new("gpt", "GPT-6.1", codex, [], "")])
            ];
            var providers = typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.Providers))!;
            providers.SetValue(vm, catalog);
            vm.ActiveThread = thread;
            Require(vm.SelectedProvider?.InstanceId == reply.InstanceId && vm.SelectedModel?.Id == reply.ModelId,
                "the reply model starts on Traex, distinct from the OpenCode mention target");
            var before = (vm.SelectedProvider, vm.SelectedModel);
            var composer = new Composer { DataContext = vm, VerticalAlignment = VerticalAlignment.Bottom };
            var window = new Window { Width = 900, Height = 630, Content = composer };
            try
            {
                window.Show();
                Pump(130);
                var input = composer.FindControl<TextBox>("MessageInput")!;
                var rows = composer.FindControl<ItemsControl>("SuggestionRows")!;
                Draft("See @gpt");
                WaitFor(() => vm.ComposerSuggestions.Any(row => row.Detail == "gpt.md") &&
                    rows.ContainerFromIndex(0) is { IsEffectivelyVisible: true, Bounds.Height: > 0 },
                    "the real menu settled with the matching project file");
                Require(Models().Order().SequenceEqual(["model:opencode/traex-gpt", "model:traex/gpt"]) &&
                    vm.ComposerSuggestions is [{ IsSelected: true }, _, { Detail: "gpt.md" }],
                    "the local @ menu offers both serving models ahead of the matching file");
                var previousOffer = vm.ComposerSuggestions[0];
                var presenter = input.GetVisualDescendants().OfType<TextPresenter>().Single();
                presenter.PreeditText = "未提交";
                try
                {
                    var key = new KeyEventArgs { Key = Key.Tab };
                    typeof(Composer).GetMethod("HandleInputKey", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(composer, [input, key]);
                    Require(!key.Handled && input.Text == "See @gpt  now", "preedit owns the Tab key");
                }
                finally { presenter.PreeditText = ""; }
                Press(Key.Up, PhysicalKey.ArrowUp);
                Press(Key.Tab, PhysicalKey.Tab);
                Require(input.Text == "See [gpt.md](gpt.md)  now", "the original file row still inserts its link");

                Draft("Fresh @pus");
                WaitFor(() => vm.ComposerSuggestions is [{ Detail: "pus.md", IsSelected: true }],
                    "a later file-only menu has replaced the old model offer");
                var current = vm.ComposerSuggestions[0];
                // Replay the exact native row captured before the menu was replaced.
                typeof(Composer).GetMethod("AcceptSuggestion", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(composer, [vm, previousOffer]);
                Require(vm.IsComposerMenuOpen && ReferenceEquals(vm.ComposerSuggestions.Single(), current) &&
                    input.Text == "Fresh @pus  now" && input.CaretIndex == "Fresh @pus".Length,
                    "a delayed model click cannot close or change a newer file menu");
                Press(Key.Tab, PhysicalKey.Tab);
                Require(input.Text == "Fresh [pus.md](pus.md)  now", "the newer menu remains usable");

                Draft("File @gpt");
                WaitFor(() => Models().Length == 2 && vm.ComposerSuggestions.Count == 3, "both kinds of row are visible");
                Press(Key.Up, PhysicalKey.ArrowUp);
                ExpireFileCache();
                Press(Key.Tab, PhysicalKey.Tab);
                Require(input.Text == "File @gpt  now" && !vm.IsComposerMenuOpen, "an expired path cannot be inserted");

                foreach (var query in new[] { "", "g", "pus", "yz" })
                {
                    Draft("Check @" + query);
                    WaitFor(() => vm.IsComposerMenuOpen && vm.ComposerSuggestions.Any(row => row.Detail ==
                        (query is "" or "g" ? "gpt.md" : query + ".md")), "the control query has a settled file");
                    Require(Models().Length == 0, "bare, short or inside-word matches must not crowd out files");
                    Press(Key.Escape, PhysicalKey.Escape);
                }

                Draft("Use @cafe\u0301");
                WaitFor(() => Models() is ["model:pi/cafe"], "decomposed accents match the same model name");
                Press(Key.Escape, PhysicalKey.Escape);
                foreach (var query in new[] { "opencode:traex", "opencode/gpt", "opencode-gpt" })
                {
                    Draft("Use @" + query);
                    WaitFor(() => Models() is ["model:opencode/traex-gpt"], "provider and model words narrow to one row");
                    Press(Key.Tab, PhysicalKey.Tab);
                    const string inserted = "Use model:opencode/traex-gpt ";
                    Require(input.IsFocused && !vm.IsComposerMenuOpen && input.Text == inserted + " now" &&
                        vm.ComposerText == input.Text && input.CaretIndex == inserted.Length,
                        "Tab inserts only the wire reference and reuses one space before the untouched suffix");
                }

                var undo = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.Z, undo, PhysicalKey.Z, "z");
                window.KeyRelease(Key.Z, undo, PhysicalKey.Z, "z");
                WaitFor(() => input.Text == "Use @opencode-gpt  now" && vm.ComposerText == input.Text,
                    "one native Undo restores the original query and all the surrounding author text");

                // Undo may reopen the hyphenated query. Its result has the same
                // wire token, so wait for the slash query's own row before aging it.
                var undoneMenu = vm.ComposerSuggestions;
                Draft("Mention @opencode/gpt", "\tkeep\nnext");
                WaitFor(() => !ReferenceEquals(undoneMenu, vm.ComposerSuggestions) && vm.IsComposerMenuOpen &&
                    Models() is ["model:opencode/traex-gpt"] && vm.ComposerSuggestions is [{ IsSelected: true }] &&
                    input.Text == "Mention @opencode/gpt\tkeep\nnext" && vm.ComposerText == input.Text &&
                    input.IsFocused && input.CaretIndex == "Mention @opencode/gpt".Length &&
                    input.SelectionStart == input.CaretIndex && input.SelectionEnd == input.CaretIndex,
                    "the new slash query owns the highlighted row and collapsed caret");
                ExpireFileCache();
                Press(Key.Tab, PhysicalKey.Tab);
                Require(input.Text == "Mention model:opencode/traex-gpt \tkeep\nnext" &&
                    input.CaretIndex == "Mention model:opencode/traex-gpt ".Length && !vm.IsComposerMenuOpen,
                    "file cache age cannot veto a live model reference or consume tab and newline text: " +
                    $"text={input.Text}, caret={input.CaretIndex}, menu={vm.IsComposerMenuOpen}");

                Draft("List @extended");
                WaitFor(() => vm.ComposerSuggestions.Any(row => row.Detail == "extended.md"),
                    "the existing file list settles for the variant query");
                const string wire = "model:claude/claude-sonnet-4-6[1m]";
                Require(vm.ComposerSuggestions is [{ IsSelected: true } variant, { Detail: "extended.md" }] &&
                    variant.InsertText == wire, "the live model menu offers the whole [1m] id before its matching file");
                Press(Key.Tab, PhysicalKey.Tab);
                Require(input.Text == $"List {wire}  now" && vm.ComposerText == input.Text &&
                    input.CaretIndex == $"List {wire} ".Length && input.IsFocused && !vm.IsComposerMenuOpen,
                    "Tab inserts the complete model identity and preserves the caret and following text");
                window.KeyPress(Key.Z, undo, PhysicalKey.Z, "z");
                window.KeyRelease(Key.Z, undo, PhysicalKey.Z, "z");
                WaitFor(() => input.Text == "List @extended  now" && vm.ComposerText == input.Text,
                    "one Undo restores the query and untouched suffix");

                Draft("Old @gpt");
                WaitFor(() => Models().Length == 2, "an offer is visible before replacing the catalog");
                providers.SetValue(vm, catalog.Select(provider => provider with { }).ToArray());
                Press(Key.Tab, PhysicalKey.Tab);
                Require(input.Text == "Old @gpt  now" && !vm.IsComposerMenuOpen,
                    "a stale catalog cannot authorize a model mention");
                Draft("Moved @gpt");
                WaitFor(() => Models().Length == 2, "a fresh model offer belongs to its checkout");
                vm.Projects[projectIndex] = new("fixture", "Fixture", "local", root.CreateSubdirectory("other").FullName);
                Press(Key.Tab, PhysicalKey.Tab);
                Require(input.Text == "Moved @gpt  now" && !vm.IsComposerMenuOpen &&
                    before == (vm.SelectedProvider, vm.SelectedModel) && vm.Attachments.Count == 0 &&
                    engine.GetThread(thread.ThreadId) is { Turns.Count: 0 } stored && stored.Selection == reply,
                    "checkout replacement rejects old rows and mentioning never switches model, attaches or sends");

                string[] Models() => vm.ComposerSuggestions.Select(item => item.InsertText)
                    .Where(text => text.StartsWith("model:", StringComparison.Ordinal)).ToArray();
                void ExpireFileCache()
                {
                    var cache = typeof(MainWindowViewModel).GetField("_composerFiles",
                        BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
                    cache.GetType().GetProperty("Expires")!.SetValue(cache, DateTimeOffset.UnixEpoch);
                }
                void Draft(string prefix, string suffix = "  now")
                {
                    Require(input.Focus(), "the native composer has focus");
                    input.Text = prefix + suffix;
                    input.CaretIndex = input.SelectionStart = input.SelectionEnd = prefix.Length;
                }
                void Press(Key key, PhysicalKey physical)
                {
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                    Pump(90);
                }
            }
            finally { window.Close(); }
        }
        finally { root.Delete(recursive: true); }
    }
}
