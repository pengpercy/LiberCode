using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeForkRepositoryIdentity()
    {
        const string origin = "git@github.com:julius/t3code-fork.git", upstream = "git@github.com:T3Tools/t3code.git";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("lc-native-fork-identity-");
        var gh = Environment.GetEnvironmentVariable("GH_REPO");
        var locks = Environment.GetEnvironmentVariable("GIT_OPTIONAL_LOCKS");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GIT_OPTIONAL_LOCKS", "0");
            Checkout("fork", origin, upstream, "T3Tools/t3code", "julius/t3code-fork");
            Checkout("same", "git@github.com:t3tools/t3code.git", upstream, "T3Tools/t3code", null);
            Checkout("origin-only", origin, null, "julius/t3code-fork", null);
            Console.WriteLine("Native fork identity: selected checkout shows exact upstream and fork, omits duplicates/no upstream, and does not change Git.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_REPO", gh);
            Environment.SetEnvironmentVariable("GIT_OPTIONAL_LOCKS", locks);
            root.Delete(recursive: true);
        }

        void Checkout(string name, string originUrl, string? upstreamUrl, string canonical, string? fork)
        {
            var repo = root.CreateSubdirectory(name).FullName;
            Git("init", "-qb", "main");
            Git("config", "user.name", "Fixture");
            Git("config", "user.email", "fixture@example.invalid");
            Git("config", "commit.gpgsign", "false");
            Git("config", "core.hooksPath", Path.Combine(root.FullName, "no-hooks"));
            Git("config", "core.autocrlf", "false");
            var file = Path.Combine(repo, "notes.txt");
            File.WriteAllText(file, "original\n");
            Git("add", "--", "notes.txt");
            Git("commit", "-qm", "initial");
            Git("remote", "add", "origin", originUrl);
            if (upstreamUrl is not null) Git("remote", "add", "upstream", upstreamUrl);
            File.WriteAllText(file, "staged\n");
            Git("add", "--", "notes.txt");
            File.WriteAllText(file, "unstaged\n");
            var configPath = Path.Combine(repo, ".git", "config");
            var indexPath = Path.Combine(repo, ".git", "index");
            var config = File.ReadAllBytes(configPath);
            var index = File.ReadAllBytes(indexPath);
            var head = Git("rev-parse", "HEAD");
            var symbolic = Git("symbolic-ref", "HEAD");
            var refs = Git("for-each-ref", "--format=%(refname) %(objectname)");
            var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine());
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm,
                new GitHubSourceControlService(new ProjectMachine("offline", (_, executable, _, _, _, _) =>
                    throw new InvalidOperationException($"Unexpected hosted process: {executable}"))));
            Require(AddLocalProjectFixture(vm, repo) is null, "native Details owns an actual selected offline Git checkout");
            var details = new ThreadDetails { DataContext = vm };
            var window = new Window { Width = 560, Height = 820, Content = details };
            window.Show();
            window.Activate();
            try
            {
                vm.IsThreadDetailsOpen = true;
                WaitFor(() => vm.IsDetailsGitAvailable && vm.DetailsBranchName == "main" && vm.DetailsBranches.Contains("main"),
                    "real Details consumes the selected local Git branch before identity assertions");
                WaitFor(() => Visible("DetailsRepositoryIdentityText")?.Text == canonical &&
                    (fork is null || Visible("DetailsForkOriginIdentityText") is { } label &&
                        label.Text == fork && Equals(ToolTip.GetTip(label), originUrl)),
                    fork is not null ? "W1047 red: actual Git Details must show the selected checkout's canonical upstream and distinct fork origin." :
                    "native Details renders canonical identity from local config");
                if (fork is null)
                    Require(Visible("DetailsForkOriginIdentityText") is null, "no duplicate fork identity without a distinct upstream");
                Require(File.ReadAllBytes(configPath).SequenceEqual(config) && File.ReadAllBytes(indexPath).SequenceEqual(index) &&
                    File.ReadAllText(file) == "unstaged\n" && Git("rev-parse", "HEAD") == head &&
                    Git("symbolic-ref", "HEAD") == symbolic && Git("for-each-ref", "--format=%(refname) %(objectname)") == refs,
                    "identity observation is entirely read-only");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }

            TextBlock? Visible(string control) => details.GetVisualDescendants().OfType<TextBlock>()
                .SingleOrDefault(x => x.Name == control && x.IsEffectivelyVisible);

            string Git(params string[] args)
            {
                var psi = new ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var k in psi.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                    psi.Environment.Remove(k);
                psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
                psi.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
                psi.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                psi.Environment["GIT_ALLOW_PROTOCOL"] = "file";
                foreach (var arg in args) psi.ArgumentList.Add(arg);
                using var p = Process.Start(psi)!;
                var output = p.StandardOutput.ReadToEnd();
                var error = p.StandardError.ReadToEnd();
                if (!p.WaitForExit(3000) || p.ExitCode != 0) throw new InvalidOperationException(error);
                return output;
            }
        }
    }
}
