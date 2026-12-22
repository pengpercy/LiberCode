using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LiberCode.Contracts;
using LiberCode.Core.Projects;
using LiberCode.Core.Git;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly string _projectImportDataRoot;
    internal TimeProvider ProjectImportClock { get; set; } = TimeProvider.System;

    // Only an ordinary .git directory is eligible for a default pick. Other
    // roots (including worktree pointers) remain visible and manually selectable.
    private static bool IsOrdinaryImportGitCheckout(string root)
    {
        try
        {
            var git = Path.Combine(root, ".git");
            return Ordinary(root, directory: true) && Ordinary(git, directory: true) &&
                Ordinary(Path.Combine(git, "HEAD"), directory: false) &&
                Ordinary(Path.Combine(git, "objects"), directory: true) &&
                Ordinary(Path.Combine(git, "refs"), directory: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }

        static bool Ordinary(string path, bool directory)
        {
            var attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
                attributes.HasFlag(FileAttributes.Directory) == directory;
        }
    }

    // Filter only the local project picker after the scanner has resolved duplicate session IDs.
    // Compare normalized paths, not prefixes: a workspace below one of these roots is still valid.
    private HashSet<string> ReservedLocalImportRoots() =>
        new[] { ProjectBrowserHome, Path.GetTempPath(), _projectImportDataRoot }
            .Select(path => NormalizeProjectDirectory(path)).OfType<string>().ToHashSet(ProjectWorkspace.PathComparer);

    // Other desktop tools can leave source transcripts in their temporary
    // checkout sandboxes. Do not turn a conventional T3 sandbox into a project.
    // This is a component check only, never an alias/realpath lookup or a
    // restriction on explicitly adding a project by folder.
    private static bool IsT3ImportWorktreeSandbox(string canonicalPath)
    {
        var parentIsT3 = false;
        var comparer = ProjectWorkspace.PathComparer;
        foreach (var component in canonicalPath.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (parentIsT3 && comparer.Equals(component, "worktrees")) return true;
            parentIsT3 = comparer.Equals(component, ".t3");
        }
        return false;
    }

    private static bool IsExistingLocalImportDirectory(string path) =>
        Path.IsPathFullyQualified(path) && NormalizeProjectDirectory(path) is { } canonical &&
        ProjectWorkspace.PathComparer.Equals(path, canonical) && !IsT3ImportWorktreeSandbox(canonical) &&
        Directory.Exists(canonical);

    private async Task<(IReadOnlyList<ImportedProjectChoice> Projects, string? Error)> ScanProjectSessionsAsync(
        ProviderDevice device, CancellationToken cancellation)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _hostLifetime.Token);
        var token = lifetime.Token;
        var providers = ProviderSetup.DistinctNativeSessionSources(Providers.Where(provider =>
            (provider.Configuration?.RemoteHost ?? "") == device.Host)).ToArray();
        var results = await Task.WhenAll(providers.Select(provider => Task.Run(async () =>
        {
            try { return (Sessions: await _providerSetup.ScanNativeSessionsAsync(provider, token), Error: (string?)null); }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or ArgumentException or NotSupportedException or
                UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
            {
                return (Sessions: (IReadOnlyList<NativeSessionCandidate>)[], Error: $"{provider.DisplayName}: {ex.Message}");
            }
        }, token)));
        var local = device.Host.Length == 0;
        token.ThrowIfCancellationRequested();
        if (local && !Settings.OwnsLocalProjectImportRoute(device)) return ([], null);
        var reserved = local ? ReservedLocalImportRoots() : null;
        var registered = local ? Projects.Where(project => !project.IsRemote)
            .Select(project => NormalizeProjectDirectory(project.Location)).OfType<string>()
            .ToHashSet(ProjectWorkspace.PathComparer) : null;
        var now = local ? ProjectImportClock.GetUtcNow() : default;
        var cutoff = local ? now.AddDays(-30) : default;
        var groupLocal = local && Settings.ExplainsLocalImportGrouping;
        // One worker for the bounded scanner results, one directory observation
        // per normalized local group. A local path can itself live on a slow mount.
        var projects = local ? await Task.Run(BuildChoices, token).WaitAsync(token) : BuildChoices();
        token.ThrowIfCancellationRequested();
        if (local && !Settings.OwnsLocalProjectImportRoute(device)) return ([], null);
        // Only the expressly described local scan may read fixed origin
        // metadata. No other root, route, transport or import is affected.
        if (groupLocal)
        {
            using var groupBudget = CancellationTokenSource.CreateLinkedTokenSource(token);
            groupBudget.CancelAfter(TimeSpan.FromSeconds(6));
            try
            {
                // No UI-thread filesystem/mount probe. The array is not
                // published yet; route changes cancel this owned worker and
                // it drains before the results can reach the picker.
                await Task.Run(async () =>
                {
                    foreach (var choice in projects.Take(128))
                    {
                        groupBudget.Token.ThrowIfCancellationRequested();
                        var observation = await GitImportOriginReader.ObserveAsync(choice.Location, groupBudget.Token);
                        if (observation is null) continue;
                        choice.Origin = observation.Origin;
                        choice.IsOtherFolder = observation.IsOtherFolder;
                    }
                }, groupBudget.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            token.ThrowIfCancellationRequested();
            if (!Settings.OwnsLocalProjectImportRoute(device)) return ([], null);
        }
        var errors = results.Select(result => result.Error).OfType<string>().ToArray();
        return (projects, errors.Length == 0 ? null : string.Join("\n", errors));

        ImportedProjectChoice[] BuildChoices() => results.SelectMany(item => item.Sessions)
            .GroupBy(item => ImportProjectPath(item.Folder, local), local ? ProjectWorkspace.PathComparer : StringComparer.Ordinal)
            .Where(group =>
            {
                token.ThrowIfCancellationRequested();
                return reserved?.Contains(group.Key) != true && (!local || IsExistingLocalImportDirectory(group.Key));
            })
            .OrderByDescending(group => group.Max(item => item.UpdatedAt))
            .ThenByDescending(group => group.Max(item => item.UpdatedAt) is null ? group.Max(item => item.SourceModifiedAt) : null)
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var sessions = group.OrderByDescending(item => item.UpdatedAt)
                    .ThenByDescending(item => item.UpdatedAt is null ? item.SourceModifiedAt : null)
                    .ThenBy(item => item.Id, StringComparer.Ordinal)
                    .ThenBy(item => item.Provider.InstanceId, StringComparer.Ordinal)
                    .ThenBy(item => item.File, StringComparer.Ordinal).ToArray();
                return new ImportedProjectChoice(group.Key, sessions)
                {
                    IsSelected = local && sessions.Length >= 3 &&
                        sessions[0].UpdatedAt is { } latest && latest >= cutoff && latest <= now &&
                        registered?.Contains(group.Key) == false && IsOrdinaryImportGitCheckout(group.Key)
                };
            }).ToArray();
    }

    private async Task<string> ImportProjectSessionsAsync(ProviderDevice device, IReadOnlyList<ImportedProjectChoice> selected,
        bool includeSessions, CancellationToken cancellation)
    {
        if (PersistentEngine is not { } store) throw new InvalidOperationException(UiText.T("项目导入需要本地数据库。"));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _hostLifetime.Token);
        var token = lifetime.Token;
        var newProjects = 0;
        var newThreads = 0;
        var failures = 0;
        var local = device.Host.Length == 0;
        var comparer = local ? ProjectWorkspace.PathComparer : StringComparer.Ordinal;
        var reserved = local ? ReservedLocalImportRoots() : null;
        foreach (var candidate in selected)
        {
            token.ThrowIfCancellationRequested();
            var location = candidate.Location;
            if (local && (!OwnsLocalChoice(candidate) || IsT3ImportWorktreeSandbox(location))) continue;
            if (reserved?.Contains(ImportProjectPath(location, local)) == true) continue;
            var project = Projects.FirstOrDefault(item => (item.Configuration.RemoteHost ?? "") == device.Host &&
                item.Location.Length > 0 && comparer.Equals(ImportProjectPath(item.Location, local), location));
            var id = project?.Id ?? ImportKey("project", device.Host, local && OperatingSystem.IsWindows() ? location.ToUpperInvariant() : location);
            var name = project?.Name ?? candidate.Label;
            var configuration = project?.Configuration ?? new ProjectConfiguration { RemoteHost = local ? null : device.Host };
            var threads = new List<ThreadRecord>();
            var appendExisting = new HashSet<string>(StringComparer.Ordinal);
            bool CanRefreshImport(string threadId) => !_archivedThreads.Contains(threadId) &&
                threadId != ActiveThread?.ThreadId && threadId != SideThread?.ThreadId &&
                Threads.FirstOrDefault(item => item.ThreadId == threadId) is { } visible && !IsRunning(visible);
            if (includeSessions)
                foreach (var session in candidate.Sessions)
                {
                    token.ThrowIfCancellationRequested();
                    if ((session.Provider.Configuration?.RemoteHost ?? "") != device.Host ||
                        !comparer.Equals(ImportProjectPath(session.Folder, local), location)) continue;
                    var threadId = ImportKey("import", device.Host, session.Provider.InstanceId, session.Id);
                    try
                    {
                        if (store.GetThread(threadId) is { } existing)
                        {
                            if (existing.ImportedConversation is null || !CanRefreshImport(threadId)) continue;
                            appendExisting.Add(threadId);
                        }
                        var history = await _providerSetup.ReadNativeSessionAsync(session, token);
                        threads.Add(BuildImportedThread(history, threadId, id, name, device.Label));
                    }
                    catch (System.Text.Json.JsonException) when (!token.IsCancellationRequested)
                    {
                        System.Diagnostics.Trace.TraceWarning("Native conversation import skipped an unreadable local record.");
                        failures++;
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested && ex is IOException or
                        UnauthorizedAccessException or System.ComponentModel.Win32Exception or OperationCanceledException)
                    {
                        System.Diagnostics.Trace.TraceInformation("Native conversation import skipped: {0}", ex.Message);
                        failures++;
                    }
                }

            token.ThrowIfCancellationRequested();
            if (local && (!OwnsLocalChoice(candidate) ||
                !await Task.Run(() => IsExistingLocalImportDirectory(location), token).WaitAsync(token))) continue;
            token.ThrowIfCancellationRequested();
            if (project is not null && (!Projects.Contains(project) || project.IsArchived ||
                    (project.Configuration.RemoteHost ?? "") != device.Host ||
                    !comparer.Equals(ImportProjectPath(project.Location, local), location)))
                continue;
            if (project is null && Projects.Any(item => item.Id == id ||
                    (item.Configuration.RemoteHost ?? "") == device.Host && item.Location.Length > 0 &&
                    comparer.Equals(ImportProjectPath(item.Location, local), location)))
                continue;
            var candidates = threads.Where(thread => !appendExisting.Contains(thread.ThreadId) || CanRefreshImport(thread.ThreadId)).ToArray();
            // Directory existence was just observed, not pinned. Recheck the
            // exact picker ownership after that possibly slow filesystem call.
            if (local && !OwnsLocalChoice(candidate)) continue;
            var result = store.ImportProjectHistoryChanges(id, location, configuration, candidates, appendExisting);
            newThreads += result.Inserted;
            if (project is null)
            {
                AddProjectOption(id, name, device.Label, location);
                newProjects++;
            }
            foreach (var thread in result.Accepted)
            {
                var index = Threads.ToList().FindIndex(item => item.ThreadId == thread.ThreadId);
                if (index < 0)
                    Threads.Add(thread);
                else
                {
                    // Import is passive. Preserve sidebar-only metadata, and never rebind an open conversation.
                    var prior = Threads[index];
                    Threads[index] = thread with { Title = prior.Title, IsPinned = prior.IsPinned, IsSettled = prior.IsSettled };
                }
            }
            UpdateThreadRows();
        }

        return string.Format(UiText.T("已导入 {0} 个项目、{1} 个会话。读取失败 {2} 个。"), newProjects, newThreads, failures);

        bool OwnsLocalChoice(ImportedProjectChoice candidate) =>
            !IsOrchestrationClosing && Settings.OwnsLocalProjectImportRoute(device) &&
            Settings.ImportProjectChoices.Any(choice => ReferenceEquals(choice, candidate) && choice.IsSelected);
    }

    private ThreadRecord BuildImportedThread(NativeSessionHistory history, string id, string projectId, string projectName, string device)
    {
        var candidate = history.Candidate;
        var provider = candidate.Provider;
        var model = provider.Models.FirstOrDefault(item => item.Id == history.Model) ?? provider.Models.FirstOrDefault();
        var selection = new ModelSelection(provider.InstanceId, provider.Driver, model?.Id ?? history.Model, model?.DefaultEffort ?? "");
        var turns = new List<ChatTurnRecord>();
        NativeSessionMessage? prompt = null;
        var answer = new StringBuilder();
        void CompleteTurn()
        {
            if (prompt is null) return;
            turns.Add(new(ImportKey("turn", id, turns.Count.ToString(CultureInfo.InvariantCulture)), prompt.Content, answer.ToString(),
                provider.DisplayName, model?.Label ?? history.Model, "", prompt.CreatedAt?.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture) ?? "", [], [],
                Execution: new(selection, null, null, Started: false)));
            answer.Clear();
        }

        foreach (var message in history.Messages)
        {
            if (message.Role == "user")
            {
                CompleteTurn();
                prompt = message;
            }
            else if (prompt is not null)
            {
                if (answer.Length > 0) answer.Append("\n\n");
                answer.Append(message.Content);
            }
        }
        CompleteTurn();
        return new ThreadRecord(id, projectId, projectName, projectName[..Math.Min(2, projectName.Length)].ToUpperInvariant(),
            candidate.Title, device, ThreadStatus.Completed, "", selection, DefaultRuntimeMode, InteractionMode.Default,
            false, false, [provider.Driver], turns)
        {
            LastActivityAt = candidate.UpdatedAt,
            ImportedOmittedMessageCount = history.OmittedMessageCount,
            ImportedConversation = new(provider.InstanceId, candidate.Id, candidate.Folder,
                provider.Configuration?.RemoteHost ?? "", provider.Configuration?.HomePath ?? "", turns[^1].TurnId)
        };
    }

    private static ProviderInstanceInfo ProjectProvider(ProviderInstanceInfo provider, ProjectOption? project, string? directory = null)
    {
        if (project is not { Configuration.RemoteHost: { Length: > 0 } host }) return provider;
        if (provider.Configuration is not { } configuration || configuration.RemoteHost != host)
            throw new InvalidOperationException(UiText.T("请选择项目所在 SSH 设备上的提供方。"));
        return provider with { Configuration = configuration with { RemoteWorkingDirectory = directory ?? project.Location } };
    }

    private static ProviderSessionCheckpoint? ImportedCheckpoint(ThreadRecord thread, IReadOnlyList<ChatTurnRecord> history,
        ProviderInstanceInfo provider, ProviderLaunch launch, string directory, string scope)
    {
        // A typed refusal leaves the user's input visible, but it was never
        // sent and must not move the anchor off the imported conversation.
        var last = history.LastOrDefault(turn => turn.Execution is not { Started: false, ResumeRefusal: not null });
        if (thread.ImportedConversation is not { } imported || last?.TurnId != imported.LastImportedTurn ||
            imported.InstanceId != provider.InstanceId || imported.Host != (launch.Remote?.Host ?? "") ||
            imported.ConfiguredHome != (provider.Configuration?.HomePath ?? "") ||
            !ProviderSessionCheckpoint.IsNativeSessionId(imported.SessionId))
            return null;
        var runFolder = ImportProjectPath(launch.Remote?.Directory ?? directory, launch.Remote is null);
        var importedFolder = ImportProjectPath(imported.Folder, launch.Remote is null);
        return (launch.Remote is null ? ProjectWorkspace.PathComparer : StringComparer.Ordinal).Equals(runFolder, importedFolder)
            ? new(scope, imported.SessionId, imported.LastImportedTurn, ImportedAnchor: true) : null;
    }

    private static string ImportProjectPath(string path, bool local) =>
        local ? NormalizeProjectDirectory(path) ?? path : path == "/" ? path : path.TrimEnd('/');

    private static string ImportKey(string prefix, params string[] values) =>
        prefix + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', values))));
}
