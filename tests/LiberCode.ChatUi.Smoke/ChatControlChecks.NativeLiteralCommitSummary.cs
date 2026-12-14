using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // GitVcsDriverCore.test.ts:8098. One offline checkout, one accepted local selection.
    internal static void NativeLiteralCommitSummary()
    {
        const string literal = "selected[1].txt", similar = "selected1.txt", title = "Add literal path";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var temporary = Directory.CreateTempSubdirectory("libercode-literal-commit-");
        var root = temporary.FullName;
        var ghRepo = Environment.GetEnvironmentVariable("GH_REPO");
        MainWindowViewModel? vm = null;
        Window? owner = null;
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Git("init", "-qb", "main");
            root = Git("rev-parse", "--show-toplevel");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "user.name", "Fixture");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(root, ".git", "no-hooks"));
            File.WriteAllText(Path.Combine(root, "README.md"), "base\n");
            Git("add", "--", "README.md");
            Git("commit", "-qm", "base");
            var parent = Git("rev-parse", "HEAD");
            var path = Path.Combine(root, literal);
            File.WriteAllText(path, "literal\n");
            File.WriteAllText(Path.Combine(root, similar), "pattern match\n");
            vm = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(AddLocalProjectFixture(vm, root) is null, "the isolated local project is selected");
            var details = new ThreadDetails { DataContext = vm };
            owner = new Window { Width = 720, Height = 740, Content = details };
            owner.Show();
            Wait(() => vm.IsDetailsGitAvailable, "local Git details are available");
            var index = Path.Combine(root, ".git", "index");
            var before = File.ReadAllBytes(index);
            var review = Open();
            Press(review.Literal);
            Require(review.Literal.IsChecked == true && review.Other.IsChecked == false, "only the literal row is checked");
            Require(Summary(review.Dialog) == literal,
                "the visible pre-commit summary must contain only selected[1].txt, never the matching selected1.txt");
            Press(review.Other);
            Require(Summary(review.Dialog) == similar + "\n" + literal, "a second selection shows both paths in plan order");
            Press(review.Literal);
            Require(Summary(review.Dialog) == similar, "unchecking removes the old selection from the summary");
            Press(review.Other);
            Require(!review.Accept.IsEffectivelyEnabled && string.IsNullOrEmpty(Summary(review.Dialog)),
                "nothing is confirmed or previewed for an empty selection");
            Press(review.Literal);
            Enter(review.Dialog, "   ");
            Require(!review.Accept.IsEffectivelyEnabled, "an invalid message cannot confirm a prior plan");
            Enter(review.Dialog, title);
            Require(review.Accept.IsEffectivelyEnabled && Summary(review.Dialog) == literal,
                "a valid message restores the literal plan");
            Unchanged();
            Press(review.Dialog.GetVisualDescendants().OfType<Button>().Single(b => b.IsCancel));
            Wait(() => !review.Dialog.IsVisible, "explicit cancel closes the selection");
            Unchanged();

            review = Open();
            Require(!review.Accept.IsEffectivelyEnabled && review.Literal.IsChecked == false,
                "cancel does not carry a selection into a new review");
            Press(review.Literal);
            Require(Summary(review.Dialog) == literal, "the second preview is still literal");
            File.WriteAllText(path, "changed\n");
            Press(review.Accept);
            Wait(() => vm.DetailsGitFeedback is "工作区已变化。未提交，请重新确认。" or "The workspace changed. Review the files again.",
                "the existing commit guard rejects a file changed after review");
            Require(File.ReadAllText(path) == "changed\n", "the newer local edit survives");
            Unchanged();

            File.WriteAllText(path, "literal\n");
            review = Open();
            Enter(review.Dialog, title);
            Press(review.Literal);
            Require(Summary(review.Dialog) == literal && !review.Other.IsChecked.GetValueOrDefault(),
                "the actual confirmation preview includes just the selected literal path");
            Unchanged();
            Press(review.Accept);
            Wait(() => vm.DetailsGitFeedback is "只提交了选中的文件，未推送。" or "Committed only the selected files. Nothing was pushed.",
                "the native action finishes the local commit");
            Require(Git("show", "--pretty=", "--name-only", "HEAD") == literal &&
                Git("status", "--porcelain") == "?? " + similar &&
                Git("show", "HEAD:" + literal) == "literal" && Git("log", "-1", "--format=%s") == title &&
                Git("rev-parse", "HEAD^") == parent && Git("diff", "--cached", "--name-only") == "" &&
                File.ReadAllText(Path.Combine(root, similar)) == "pattern match\n" && Git("remote") == "",
                "only the literal path was committed; the lookalike remains untouched and untracked");

            void Unchanged() => Require(before.AsSpan().SequenceEqual(File.ReadAllBytes(index)) &&
                Git("diff", "--cached", "--name-only") == "" && Git("rev-parse", "HEAD") == parent,
                "preview, cancellation and stale refusal leave HEAD and the actual index intact");

            (Window Dialog, CheckBox Literal, CheckBox Other, Button Accept) Open()
            {
                var dropdown = details.FindControl<Button>("GitActionsDropdownButton")!;
                dropdown.BringIntoView();
                Press(dropdown);
                var menu = (Flyout)dropdown.Flyout!;
                Wait(() => menu.IsOpen, "the Git actions flyout opens");
                Press(((Panel)menu.Content!).Children.OfType<Button>().Single(b => b.Name == "DetailsSelectedCommitButton"));
                Wait(() => owner.OwnedWindows.Any(w => w.IsVisible), "a real selected-file confirmation opens");
                var dialog = owner.OwnedWindows.Single(w => w.IsVisible);
                var rows = dialog.GetVisualDescendants().OfType<CheckBox>().Where(b => b.Classes.Contains("gitSelectedCommitFile")).ToArray();
                Require(rows.Length == 2, "both literal and similar paths are available");
                return (dialog, rows.Single(b => b.Content as string == literal), rows.Single(b => b.Content as string == similar),
                    dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("gitSelectedCommitConfirm")));
            }
        }
        finally
        {
            if (owner is not null)
            {
                foreach (var dialog in owner.OwnedWindows.ToArray()) dialog.Close();
                owner.Close();
            }
            if (vm is not null) typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            Environment.SetEnvironmentVariable("GH_REPO", ghRepo);
            temporary.Delete(recursive: true);
        }

        static string? Summary(Window dialog) => dialog.GetVisualDescendants().OfType<TextBlock>()
            .SingleOrDefault(t => t.Name == "SelectedCommitSummary" && t.IsEffectivelyVisible &&
                t.Bounds is { Width: > 0, Height: > 0 })?.Text;

        static void Enter(Window dialog, string value)
        {
            var edit = dialog.GetVisualDescendants().OfType<TextBox>().Single();
            Press(edit);
            edit.SelectAll();
            dialog.KeyTextInput(value);
            Wait(() => edit.Text == value, "the message edit reaches the dialog");
            Pump(100);
        }

        static void Press(Control control)
        {
            Point point = default;
            Wait(() => control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
                control.Bounds is { Width: > 0, Height: > 0 } && TopLevel.GetTopLevel(control) is { } surface &&
                control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), surface) is { } target &&
                surface.InputHitTest(point = target) is Visual hit && (hit == control || control.IsVisualAncestorOf(hit)),
                "real hit target " + (control.Name ?? control.GetType().Name));
            var host = TopLevel.GetTopLevel(control)!;
            host.MouseMove(point);
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            Pump(100);
        }

        static void Wait(Func<bool> ready, string why)
        {
            var clock = Stopwatch.StartNew();
            while (!ready() && clock.Elapsed < TimeSpan.FromSeconds(8)) Pump(20);
            Require(ready(), why);
        }

        string Git(params string[] args)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var command = new ProcessStartInfo("git") { WorkingDirectory = root };
            foreach (var key in command.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                command.Environment.Remove(key);
            command.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            command.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            command.Environment["GIT_ALLOW_PROTOCOL"] = "";
            command.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            foreach (var arg in args) command.ArgumentList.Add(arg);
            var result = Task.Run(() => ProjectMachine.RunProcessAsync(command, null, limit.Token)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, result.StdErr);
            return result.StdOut.TrimEnd('\r', '\n');
        }
    }
}
