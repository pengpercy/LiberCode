using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    private static void T3WorktreeContainerAdmission()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-container-ui-");
        try
        {
            var source = fixture.CreateSubdirectory("source").FullName;
            var parent = fixture.CreateSubdirectory("container").FullName;
            var child = Path.Combine(parent, "develop");
            Git(source, "init", "-b", "develop");
            File.WriteAllText(Path.Combine(source, "README.txt"), "offline fixture\n");
            Git(source, "add", "README.txt");
            Git(source, "commit", "-m", "seed");
            Git(source, "clone", "--bare", "--", source, Path.Combine(parent, ".bare"));
            File.WriteAllText(Path.Combine(parent, ".git"), "gitdir: ./.bare\n");
            Git(parent, "worktree", "add", "develop", "develop");

            using var db = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            var model = new MainWindowViewModel(db);
            var flyout = new WorkspaceFlyout { DataContext = model };
            var window = new Window { Width = 860, Height = 690, Content = flyout };
            window.Show();
            try
            {
                model.OpenAddProjectCommand.Execute(null);
                Pump(180);
                Click(window, flyout.FindControl<Button>("LocalFolderSource")!);
                var input = flyout.FindControl<TextBox>("ProjectPathField")!;
                var feedback = flyout.FindControl<TextBlock>("ProjectFolderFeedback")!;
                var submit = flyout.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("primary") &&
                    button.Content is "添加项目" or "Add Project" or "Add project");
                void Paste(string previous, string value, string expected)
                {
                    input.Text = previous;
                    input.CaretIndex = previous.Length;
                    input.Focus();
                    window.Clipboard!.SetTextAsync(value).GetAwaiter().GetResult();
                    var modifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                    window.KeyPress(Key.V, modifier, PhysicalKey.V, null);
                    window.KeyRelease(Key.V, modifier, PhysicalKey.V, null);
                    Pump(150);
                    Require(input.Text == expected, "real textbox paste respects native absolute, previous folder and scope boundary");
                }
                if (!OperatingSystem.IsWindows())
                {
                    var picked = fixture.CreateSubdirectory("Bob's Stuff").FullName;
                    var spaced = fixture.CreateSubdirectory("Monarch Money").FullName;
                    Paste("", "'" + spaced + "'", spaced);
                    Paste("~/", "'" + parent + "'", parent);
                    Paste("", picked.Replace("'", @"\'", StringComparison.Ordinal).Replace(" ", @"\ ", StringComparison.Ordinal), picked);
                    Paste("", "\"C:\\Users\\me\\My Code\"", @"C:\Users\me\My Code");
                    Paste("", @"C:\Users\me\code", @"C:\Users\me\code");
                    Paste("", @"\/server/share", "");
                    Require(!db.ReadProjectLocations().Values.Contains(picked) && !db.ReadProjectLocations().Values.Contains(parent), "clipboard paste only changes text and never registers a project");

                    foreach (var typed in new[] { @"'/Users/me/My Code'", @"/Users/me/a\ b" })
                    {
                        input.Text = "";
                        input.CaretIndex = 0;
                        foreach (var c in typed) window.KeyTextInput(c.ToString());
                        Require(input.Text == typed, "typing shell-looking text is not decoded as clipboard paste");
                    }
                    input.Text = "/Users/me";
                    input.CaretIndex = input.Text.Length;
                    window.KeyTextInput("/");
                    Require(input.Text == "/Users/me/", "typing a separator keeps exact text");
                    window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                    window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                    Require(input.Text == "/Users/me", "deleting retains regular textbox behavior");
                }
                input.Text = parent;
                Pump(80);
                Click(window, submit);
                Wait(() => feedback.IsEffectivelyVisible, "container warning is shown in actual project picker");
                Require(feedback.Text is "此文件夹不是工作树。请添加其中一个工作树作为项目。" or
                    "This folder holds worktrees but is not a checkout itself. Add one of its worktrees as the project instead.",
                    "project picker suggests adding an actual worktree");
                Require(model.IsAddProjectOpen && !db.ReadProjectLocations().Values.Contains(parent),
                    "rejected container does not create a project or close the picker");

                input.Text = child;
                Pump(100);
                Click(window, submit);
                Wait(() => db.ReadProjectLocations().Values.Contains(child), "a real linked checkout can be registered");
                Require(!db.ReadProjectLocations().Values.Contains(parent), "only the chosen linked checkout is registered");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, null);
                Pump(100);
            }
        }
        finally { fixture.Delete(recursive: true); }
        Console.WriteLine("T3 worktree container: Add Project rejects the container and registers its real linked checkout.");

        static void Wait(Func<bool> condition, string label)
        {
            var watch = Stopwatch.StartNew();
            while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(7)) Pump(40);
            Require(condition(), label);
        }

        static void Git(string directory, params string[] arguments)
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = directory };
            foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
            start.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
            foreach (var argument in new[] { "-c", "user.email=fixture@example.invalid", "-c", "user.name=Fixture",
                         "-c", "commit.gpgSign=false", "-c", "core.hooksPath=.no-fixture-hooks" }.Concat(arguments))
                start.ArgumentList.Add(argument);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var result = Task.Run(() => ProjectMachine.RunProcessAsync(start, null, timeout.Token)).GetAwaiter().GetResult();
            Require(result.ExitCode == 0, "isolated Git fixture command completed: " + result.StdErr);
        }
    }
}
