using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen packages/shared/src/paletteSearch.test.ts:438, exact complete
    // GitHub PR /files reference only. The existing synthetic local link
    // grants no new action, checkout access, remote/provider call or launch.
    internal static void NativePalettePrFiles438()
    {
        Require(OperatingSystem.IsLinux() &&
            Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
            Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
            new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }
                .All(key => Environment.GetEnvironmentVariable(key) is null),
            "isolated native synthetic project and no outbound credentials");
        const string project = "palette-pr-fixture";
        const string peerProject = "palette-pr-peer";
        const string title = "Trim model lists";
        const string canonical = "https://github.com/pingdotgg/t3code/pull/22889";
        const string files = canonical + "/files";
        const string peerUrl = "https://github.com/different/repository/pull/22889";
        const string palettePicks = "palette.thread-picks.v1";
        var root = Directory.CreateTempSubdirectory("libercode-native-palette-pr-files438-");
        try
        {
            var targetLocation = Path.GetRelativePath(Environment.CurrentDirectory, root.CreateSubdirectory("target").FullName);
            var peerLocation = Path.GetRelativePath(Environment.CurrentDirectory, root.CreateSubdirectory("peer").FullName);
            var database = Path.Combine(root.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(database);
            // Synthetic fixture-owned relative registration paths only.
            // Existing Git identity resolver refuses nonabsolute paths before
            // checking existence or starting Git. Custom icons avoid favicon discovery.
            Require(!ProjectMachine.Local.IsAbsolute(targetLocation) && !ProjectMachine.Local.IsAbsolute(peerLocation),
                "synthetic non-path project registrations cannot invoke native Git identity probe");
            store.WriteSettings([
                ("project.location:" + project, targetLocation),
                ("project.location:" + peerProject, peerLocation),
                (ProjectIconAppearance.SettingKey(project), ProjectIconAppearance.FromProjectName("Target fixture").Serialize()),
                (ProjectIconAppearance.SettingKey(peerProject), ProjectIconAppearance.FromProjectName("Peer fixture").Serialize()),
                ("providers.enableUpdateChecks", "false"),
                ("providers.configured", "[]")
            ]);
            var target = store.CreateThread(project, "Ordinary local", title, Selection);
            var peer = store.CreateThread(peerProject, "Other local", "Independent peer", Selection);
            var archived = store.CreateThread(project, "Ordinary local", "Archived peer", Selection);
            var unlinked = store.CreateThread(project, "Ordinary local", "Unlinked peer", Selection);
            // Seed only already-linked synthetic evidence through the existing
            // local storage path, never gh or a link/navigation button.
            Require(store.SetLocalPullRequestLink(project, target.ThreadId, canonical, true) &&
                store.SetLocalPullRequestLink(peerProject, peer.ThreadId, peerUrl, true) &&
                store.SetLocalPullRequestLink(project, archived.ThreadId, canonical, true),
                "existing canonical link setup only; no alias is written");
            store.WriteThreadUiStates([KeyValuePair.Create(archived.ThreadId,
                new ThreadUiState(false, false, true, null, false, null, null, null))]);
            store.WriteComposerDraft(target.ThreadId, "Keep the exact target draft");
            store.WriteComposerDraft(peer.ThreadId, "Keep the exact peer draft");
            store.WriteComposerDraft(archived.ThreadId, "Keep the exact archived draft");
            store.WriteComposerDraft(unlinked.ThreadId, "Keep the exact unlinked draft");

            var vm = new MainWindowViewModel(store);
            vm.Settings.StopProviderBackgroundRefresh();
            var palette = new WorkspaceCommandPalette(vm);
            try
            {
                var exact = vm.Threads.Single(thread => thread.ThreadId == target.ThreadId);
                vm.ActiveThread = exact;
                palette.Show();
                palette.Activate();
                Pump(180);
                var input = palette.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "PaletteSearchBox");
                var rows = palette.GetVisualDescendants().OfType<ListBox>().Single(box => box.Name == "PaletteResults");
                var status = ((Grid)palette.Content!).Children.OfType<TextBlock>().Single(text => Grid.GetRow(text) == 3);
                Require(vm.Projects.Count == 2 && vm.Projects.All(p => !p.IsRemote && !p.IsArchived && p.HasCustomIcon &&
                        !ProjectMachine.Local.IsAbsolute(p.Location)) &&
                    vm.Providers.Count == 0 && vm.Threads.Count == 4 && vm.Terminals.Count == 0 &&
                    ReferenceEquals(vm.ActiveThread, exact) && exact.Turns.Count == 0 && input.IsEffectivelyVisible &&
                    (input.IsFocused || input.Focus()), "exact ordinary local registered owner and focused native palette");
                using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
                var ids = new[] { target.ThreadId, peer.ThreadId, archived.ThreadId, unlinked.ThreadId };
                var baseline = Snapshot();
                var drafts = ids.ToDictionary(id => id, observer.ReadComposerDraftWriteGuard);
                var positions = observer.ReadThreadUiStates().OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
                var history = observer.ReadSetting(palettePicks);
                var recordReferences = vm.Threads.ToArray();
                var directoryReceipts = vm.Projects.Select(p => (p.Id, p.Location, p.CheckoutIdentity, p.CustomIcon)).ToArray();
                Require(observer.ReadComposerQueue().Count == 0 && baseline.Count(line => line.StartsWith("link|", StringComparison.Ordinal)) == 3 &&
                    observer.FindLocalPullRequestThreadIds(files, project).Count == 0,
                    "exact existing three canonical local associations, strict store still refuses /files, no queued messages");

                var canonicalRows = Query(canonical);
                Require(ExactTarget(canonicalRows, target.ThreadId, title) &&
                    Mounted(canonicalRows[0]) && Badge(canonicalRows[0]) is { } canonicalBadge &&
                    canonicalBadge.Contains("PR #22889", StringComparison.Ordinal) && Durable(),
                    "pre-existing exact canonical URL renders the sole linked target and real badge");
                var badgeText = Badge(canonicalRows[0]);
                var stableId = canonicalRows[0].StableId;
                Require(ExactTarget(Query("#22889"), target.ThreadId, title), "existing exact current-project number positive");
                Require(ExactTarget(Query(peerUrl), peer.ThreadId, peer.Title),
                    "existing other repository with same number matches only its own canonical link");
                Console.WriteLine("Native palette PR files 438 preflight: real canonical URL and current-project number return exact linked target, same-number other repository remains isolated, archived and unlinked peers absent.");

                var refusal = new[]
                {
                    "github.com", canonical.Replace("/22889", "/2288", StringComparison.Ordinal) + "/files",
                    canonical.Replace("/t3code/", "/wrong-repository/", StringComparison.Ordinal) + "/files",
                    canonical + "/files/extra", canonical + "/files?view=1", canonical + "/files#diff",
                    canonical + "/files/", canonical + "/Files", canonical + "/%66iles",
                    canonical + "//files", canonical + "/files/../files",
                    canonical.Replace("github.com", "example.invalid", StringComparison.Ordinal) + "/files",
                    canonical + "?view=1", canonical + "#diff",
                    canonical.Replace("/22889", "/022889", StringComparison.Ordinal) + "/files"
                };
                foreach (var query in refusal)
                    Require(Query(query).Length == 0 && Durable(),
                        "strict passive refusal does not expose any linked conversation: " + query);
                Console.WriteLine("Native palette PR files 438 controls: exact local ownership and short/wrong repository, noncanonical path, query, fragment, encoding and host refusals preserved.");

                var measured = Query(files);
                var accepted = ExactTarget(measured, target.ThreadId, title) && Mounted(measured[0]) &&
                    measured[0].StableId == stableId && Badge(measured[0]) == badgeText;
                Require(Durable(), "actual passive /files query does not navigate, write or request a provider");
                Console.WriteLine($"Native palette PR files 438 measured: threadResults={measured.Length}; exactLinkedRow={accepted}; existing canonical owner unchanged.");
                if (measured.Length == 0)
                    Console.WriteLine("Native palette PR files 438 old outcome: the exact complete /files reference has zero visible linked rows although its canonical URL owns one.");
                Require(accepted,
                    "Native palette PR files 438 regression: exact complete /files reference must find the same current already-linked local palette row");
                Require(ExactTarget(Query(canonical), target.ThreadId, title) && Durable(),
                    "returning to canonical physical query retains existing target and all durable identities");
                Console.WriteLine("Native palette PR files 438 accepted: exact complete /files reference and canonical URL show the same existing local linked row and badge; refusal controls and durable owner unchanged.");

                WorkspacePaletteItem[] Query(string query)
                {
                    Require(input.Focus(), "actual native palette search owns input");
                    input.SelectAll();
                    palette.KeyTextInput(query);
                    WaitFor(() => input.Text == query && input.IsFocused &&
                        status.Text != UiText.T("正在搜索会话消息…"), "actual physical query settles without selecting a result");
                    // A positive item may set the help immediately while the
                    // existing message search completes; the inert fixture has
                    // no turns and we never issue a message or click a row.
                    Pump(330);
                    Require(input.Text == query && input.IsFocused && ReferenceEquals(vm.ActiveThread, exact),
                        "actual typed query preserves focused native field and current thread");
                    var actual = rows.Items.OfType<WorkspacePaletteItem>().Where(item => item.Kind == 1).ToArray();
                    Require(actual.All(Mounted), "each actual result is mounted with same data-context identity");
                    return actual;
                }

                bool ExactTarget(WorkspacePaletteItem[] results, string id, string expectedTitle) =>
                    results.Length == 1 && results[0].ThreadId == id && results[0].Label == expectedTitle &&
                    results[0].MatchesLinkedPullRequest && results[0].MessageRank is null &&
                    !string.IsNullOrEmpty(results[0].StableId);

                bool Mounted(WorkspacePaletteItem item) => rows.GetVisualDescendants().OfType<ListBoxItem>()
                    .Any(row => row.IsEffectivelyVisible && row.Bounds.Height > 0 && ReferenceEquals(row.DataContext, item) &&
                        row.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                            (text.Text == item.Label || text.Inlines is { } inlines &&
                                string.Concat(inlines.OfType<Run>().Select(run => run.Text)) == item.Label)));

                string? Badge(WorkspacePaletteItem item) => rows.GetVisualDescendants().OfType<TextBlock>()
                    .SingleOrDefault(text => text.IsEffectivelyVisible && text.Classes.Contains("paletteLinkedPullRequestBadge") &&
                        ReferenceEquals(text.Tag, item))?.Text;

                bool Durable() => Snapshot().SequenceEqual(baseline) &&
                    observer.ReadThreadUiStates().OrderBy(pair => pair.Key, StringComparer.Ordinal).SequenceEqual(positions) &&
                    ids.All(id => observer.ReadComposerDraftWriteGuard(id) == drafts[id]) &&
                    observer.ReadSetting(palettePicks) == history && observer.ReadComposerQueue().Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(files, project).Count == 0 &&
                    vm.Threads.SequenceEqual(recordReferences, ReferenceEqualityComparer.Instance) &&
                    ReferenceEquals(vm.ActiveThread, exact) && vm.Terminals.Count == 0 && vm.Providers.Count == 0 &&
                    vm.Projects.Select(p => (p.Id, p.Location, p.CheckoutIdentity, p.CustomIcon)).SequenceEqual(directoryReceipts);

                IReadOnlyList<string> Snapshot()
                {
                    // Read only our isolated synthetic fixture and only the
                    // exact thread/link rows, not a real repository or user DB.
                    using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                    {
                        DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false
                    }.ToString());
                    connection.Open();
                    var result = new List<string>();
                    foreach (var (prefix, sql) in new[]
                    {
                        ("thread|", "SELECT thread_id, payload_json, updated_at FROM threads ORDER BY thread_id"),
                        ("link|", "SELECT tracker,host_key,scope_key,issue_key,thread_id FROM local_issue_thread_links ORDER BY tracker,host_key,scope_key,issue_key,thread_id"),
                        ("event-count|", "SELECT COUNT(*) FROM events"),
                        ("project|", "SELECT key,value FROM app_settings WHERE key LIKE 'project.location:%' OR key LIKE 'project.settings:%' OR key LIKE 'project.icon:%' ORDER BY key")
                    })
                    {
                        using var command = connection.CreateCommand();
                        command.CommandText = sql;
                        using var reader = command.ExecuteReader();
                        while (reader.Read())
                            result.Add(prefix + string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(index =>
                                Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture))));
                    }
                    return result;
                }
            }
            finally
            {
                palette.Close();
                vm.CloseOrchestration();
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }
}
