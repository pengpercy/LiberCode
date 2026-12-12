using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePackageLinks()
    {
        // Frozen workspaceBasenameLookup.test.ts:34,43; only files recorded on this reply.
        var temp = Directory.CreateTempSubdirectory("native-package-links-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(temp.FullName, "chat.db"));
            var root = temp.CreateSubdirectory("acme");
            var cloud = Source("packages/server/src/cloud/http.ts", "server cloud");
            var web = Source("packages/web/src/index.ts", "web entry");
            var api = Source("packages/web/src/api/http.ts", "other http");
            var server = Source("packages/server/src/index.ts", "server entry");
            _ = Source("packages/other/private/unused.ts", "not in the turn");
            var foreign = Path.Combine(temp.CreateSubdirectory("external").FullName, "foreign.ts");
            File.WriteAllText(foreign, "outside the checkout");
            store.WriteSetting("project.location:acme", root.FullName);
            var thread = store.CreateThread("acme", "acme", "Shortened links", Selection);
            const string reply = "[cloud](cloud/http.ts#L2C3)\n\n[web](acme/packages/web/src/index.ts#L2-L3)\n\n" +
                "[ambiguous](src/index.ts) [partial](ud/http.ts) [unlisted](private/unused.ts) [outside](external/foreign.ts)";
            store.AppendTurn(thread.ThreadId, "", reply, Selection, files: [api, server, cloud, web,
                new("foreign.ts", foreign, null, "", "TS")]);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(thread.ThreadId) };
            var timeline = new MessagesTimeline { DataContext = vm };
            var window = new Window { Width = 900, Height = 680, DataContext = vm, Content = timeline };
            var launches = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launches.Add);
            window.Show();
            try
            {
                Pump(330);
                var chips = timeline.GetVisualDescendants().OfType<InlineFileChip>()
                    .Where(c => c.IsEffectivelyVisible && c.File is not null).ToArray();
                Require(chips.Any(c => c.File!.FullPath == cloud.FullPath && c.File.LineRange == "L2" && c.File.Column == 3),
                    "a package-relative chat link resolves the one matching recorded cloud source");
                var active = chips.Where(c => c.Content is Button { IsEnabled: true }).ToArray();
                Require(active.Length == 2 && active.Any(c => c.File!.FullPath == web.FullPath && c.File.LineRange == "L2-L3"),
                    "only the unique suffix and repeated checkout prefix become actionable");
                Require(!chips.Any(c => c.File!.FullPath == server.FullPath || c.File.FullPath == api.FullPath) &&
                    chips.All(c => c.File!.FullPath != foreign || c.Content is Button { IsEnabled: false }),
                    "ambiguous, split-segment and out-of-scope links cannot select a wrong file");
                Open(cloud, "server cloud");
                Open(web, "web entry");
                Require(vm.OpenFiles.Count == 2 && vm.OpenFiles.All(f => f.FullPath == cloud.FullPath || f.FullPath == web.FullPath) &&
                    launches.Count == 0 && store.GetThread(thread.ThreadId)!.Turns.Count == 1,
                    "navigation stays inside the existing reply and its approved files");
                Console.WriteLine("Native package links: unique suffix and checkout prefix opened, ambiguity and unlisted paths stayed inert.");

                void Open(InlineFileReference file, string marker)
                {
                    var chip = active.Single(c => c.File!.FullPath == file.FullPath);
                    Click(window, (Button)chip.Content!);
                    for (var i = 0; i < 100 && !vm.InspectorFileText.Contains(marker, StringComparison.Ordinal); i++) Pump(20);
                    Require(vm.ActiveInspectorFile?.FullPath == file.FullPath && vm.InspectorFileText.Contains(marker, StringComparison.Ordinal) &&
                        vm.InspectorFileLines.Any(line => line.Number == 2 && line.IsTarget),
                        "clicking the actual file chip opens the correct inspector contents and target line");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null);
            }

            InlineFileReference Source(string fragment, string contents)
            {
                var path = Path.Combine(root.FullName, fragment.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, $"header\n{contents}\nfooter\n");
                return new(Path.GetFileName(path), path, null, "", "TS");
            }
        }
        finally { temp.Delete(recursive: true); }
    }
}
