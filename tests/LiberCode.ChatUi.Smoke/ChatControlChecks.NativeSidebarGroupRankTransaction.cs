using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Core-only real SQLite gate for native group rank transaction. A separate
    // physical heading gesture is needed before claiming a user-facing feature.
    internal static void NativeSidebarGroupRankTransaction()
    {
        const string project = "fixture-active-group-rank";
        const string peerProject = "fixture-active-group-rank-peer-\uFFFD";
        using var fixture = new TempInspectorFindDirectory();
        var root = fixture.Root.CreateSubdirectory("project").FullName;
        var peerRoot = fixture.Root.CreateSubdirectory("peer").FullName;
        var path = Path.Combine(fixture.Root.FullName, "rank.sqlite");
        using var store = new SqliteOrchestrationEngine(path);
        using var peer = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        store.WriteSetting("project.location:" + project, root);
        store.WriteSetting("project.location:" + peerProject, peerRoot);
        store.WriteSetting(SidebarProjectScope.SettingKey, project);
        var a = Make("a"); var b = Make("b"); var g1 = Make("g1"); var g2 = Make("g2");
        var h1 = Make("h1"); var c = Make("c"); var pin = Make("pin"); var settled = Make("settled");
        var foreign = store.CreateThread(peerProject, "Peer", "foreign", Selection);
        var all = new[] { a, b, g1, g2, h1, c, pin, settled, foreign };
        var initial = all.Select((thread, i) => KeyValuePair.Create(thread.ThreadId,
            new ThreadUiState(thread == pin, thread == settled, false, null, true, i * 10,
                "literal-branch", null) { SettledAt = thread == settled ? DateTimeOffset.UtcNow : null })).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        // Place all three outsiders between real participant ranks so the
        // cold global projection must preserve their exact slots too.
        initial[pin.ThreadId] = initial[pin.ThreadId] with { SortIndex = 5 };
        initial[settled.ThreadId] = initial[settled.ThreadId] with { SortIndex = 45 };
        initial[foreign.ThreadId] = initial[foreign.ThreadId] with { SortIndex = 35 };
        store.WriteThreadUiStates(initial);
        foreach (var thread in all) store.WriteComposerDraft(thread.ThreadId, "draft:" + thread.Title);
        string? document = SidebarActiveGroupDocument.SetEnabled(null, Guid.Empty, true);
        Require(document is not null, "real local group document starts enabled");
        document = AddGroup(document!, g1.ThreadId, "G");
        document = AddGroup(document!, g2.ThreadId, "G");
        document = AddGroup(document!, h1.ThreadId, "H");
        Require(SidebarActiveGroupDocument.TryRead(document, out var groupState), "exact parsed group membership");
        var groups = groupState.Projects.Single();
        var g = groups.Groups.Single(group => group.Name == "G").Id;
        var h = groups.Groups.Single(group => group.Name == "H").Id;
        store.WriteSetting(SidebarActiveGroupDocument.Key, document!);
        var firstOrder = new[] { a, b, g1, g2, h1, c };
        var movedOrder = new[] { a, b, h1, g1, g2, c };
        var globalInitial = new[] { a, pin, b, g1, g2, foreign, h1, settled, c };
        var globalMoved = new[] { a, pin, b, h1, g1, foreign, g2, settled, c };
        var observed = ReadRows(firstOrder);
        Require(ExactOrder(firstOrder) && ExactGlobalOrder(globalInitial) && ExactOtherFields(initial) && Durable(document!),
            "independent real SQLite shelf, members, other ranks and drafts preflight");
        Console.WriteLine("native sidebar group rank preflight: six active ranked rows, G two members and H one, independent SQLite writer and unchanged pinned/settled/peer/drafts");
        Require(TryCapture(g, observed.Where(row => row.ThreadId != g2.ThreadId).ToArray(), ReadGlobal()) is null,
            "omitting a group member or any active row never obtains a rank capability");
        Require(TryCapture(g, observed.Reverse().ToArray(), ReadGlobal()) is null,
            "stale order or duplicate bounds cannot obtain a rank capability");
        var staleGlobal = ReadGlobal();
        peer.WriteThreadUiStates([KeyValuePair.Create(foreign.ThreadId, initial[foreign.ThreadId] with { SortIndex = 36 })]);
        var changedOutside = peer.ReadThreadUiStates();
        Require(TryCapture(g, observed, staleGlobal) is null &&
                SameStates(changedOutside) && ExactGlobalOrder(globalInitial) && Durable(document!),
            "outsider rank changes before capture, even without a global slot change, cannot match an old witness");
        peer.WriteThreadUiStates([KeyValuePair.Create(foreign.ThreadId, initial[foreign.ThreadId])]);
        Require(TryCapture(g,
                ReadRows(firstOrder), ReadGlobal().Where(row => row.ThreadId != foreign.ThreadId).ToArray()) is null &&
                SameStates(initial), "omitting an outsider cannot obtain a global order capability");

        peer.WriteThreadUiStates([KeyValuePair.Create(foreign.ThreadId, initial[foreign.ThreadId] with { SortIndex = 30 })]);
        var colliding = peer.ReadThreadUiStates();
        Require(TryCapture(g, ReadRows(firstOrder), ReadGlobal()) is null &&
                SameStates(colliding) && Durable(document!),
            "fresh exact global order still refuses a participant rank shared with an outsider");
        peer.WriteThreadUiStates([KeyValuePair.Create(foreign.ThreadId, initial[foreign.ThreadId])]);
        peer.WriteThreadUiStates([KeyValuePair.Create(c.ThreadId, initial[c.ThreadId] with { SortIndex = int.MaxValue })]);
        var sentinel = peer.ReadThreadUiStates();
        Require(TryCapture(g, ReadRows(firstOrder), ReadGlobal()) is null &&
                SameStates(sentinel) && Durable(document!), "rank sentinel cannot participate in a dense rank move");
        peer.WriteThreadUiStates([KeyValuePair.Create(c.ThreadId, initial[c.ThreadId])]);
        Require(SameStates(initial) && ExactGlobalOrder(globalInitial), "all independent witness mutations restored");
        Console.WriteLine("native sidebar group rank global guards: stale-before-capture outsider rank, absent outsider, shared rank and sentinel all refuse without writes");

        using (var wrongTarget = Capture(g, firstOrder))
        {
            Require(store.TryCommitSidebarGroupRankDrag(wrongTarget, Guid.Empty) is null &&
                store.TryCommitSidebarGroupRankDrag(wrongTarget, h) is null && ExactOrder(firstOrder) && Durable(document!),
                "non-group target consumes exact one-use capability without rank writes");
        }

        using (var stale = Capture(g, firstOrder))
        {
            peer.WriteThreadUiStates([KeyValuePair.Create(b.ThreadId, initial[b.ThreadId] with { SortIndex = 11 })]);
            var changed = peer.ReadThreadUiStates().ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            Require(store.TryCommitSidebarGroupRankDrag(stale, h) is null && SameStates(changed) && Durable(document!),
                "real second SQLite writer's changed bound refuses the old intent atomically");
            peer.WriteThreadUiStates([KeyValuePair.Create(b.ThreadId, initial[b.ThreadId])]);
        }
        using (var aba = Capture(g, firstOrder))
        {
            peer.WriteThreadUiStates([KeyValuePair.Create(g2.ThreadId, initial[g2.ThreadId] with { SortIndex = 31 })]);
            peer.WriteThreadUiStates([KeyValuePair.Create(g2.ThreadId, initial[g2.ThreadId])]);
            Require(SameStates(initial) && Durable(document!) && store.TryCommitSidebarGroupRankDrag(aba, h) is null && SameStates(initial),
                "two actual peer commits return exact bytes/ranks to original but retire the held native data-version capability");
        }
        using (var groupStale = Capture(g, firstOrder))
        {
            var renamed = SidebarActiveGroupDocument.Rename(document, groupState.Revision, project, h, "H newer");
            Require(renamed is not null, "second writer has independently valid changed group document");
            peer.WriteSetting(SidebarActiveGroupDocument.Key, renamed!);
            Require(store.TryCommitSidebarGroupRankDrag(groupStale, h) is null && SameStates(initial) && Durable(renamed!),
                "new document revision invalidates entire rank move without rewriting group membership");
            peer.WriteSetting(SidebarActiveGroupDocument.Key, document!);
        }
        using (var filtered = Capture(g, firstOrder))
        {
            peer.WriteSetting("workspace.sidebar.hidden-thread-tags", "hidden");
            Require(store.TryCommitSidebarGroupRankDrag(filtered, h) is null && SameStates(initial) && Durable(document!),
                "another writer's changed shelf filter retires a previously complete observation");
            Require(TryCapture(g, ReadRows(firstOrder), ReadGlobal()) is null,
                "fresh capture also refuses hidden tag shelf scope");
            peer.WriteSetting("workspace.sidebar.hidden-thread-tags", "");
        }
        // Same exact order, but interleaved members cannot be treated as a
        // contiguous raw group just because the projected sidebar groups them.
        peer.WriteThreadUiStates([KeyValuePair.Create(g2.ThreadId, initial[g2.ThreadId] with { SortIndex = 40 }),
            KeyValuePair.Create(h1.ThreadId, initial[h1.ThreadId] with { SortIndex = 30 })]);
        Require(TryCapture(g,
                ReadRows([a, b, g1, h1, g2, c]), ReadGlobal()) is null,
            "interleaved underlying group members cannot authorize an ambiguous rank move");
        peer.WriteThreadUiStates([KeyValuePair.Create(g2.ThreadId, initial[g2.ThreadId]), KeyValuePair.Create(h1.ThreadId, initial[h1.ThreadId])]);
        Console.WriteLine("native sidebar group rank stale guards: second writer bound and rank ABA, changed document and hidden filter, incomplete/interleaved shelf all refuse exact writes");

        // Obtain actual passive unpin receipts using the existing lifecycle
        // API, *before* the rank lease. The UPDATE trigger must retire moved
        // rows' old receipts, but not a row whose rank is outside the plan.
        var pinnedMoved = initial[g1.ThreadId] with { IsPinned = true };
        var pinnedUntouched = initial[a.ThreadId] with { IsPinned = true };
        store.WriteThreadUiStates([KeyValuePair.Create(g1.ThreadId, pinnedMoved),
            KeyValuePair.Create(a.ThreadId, pinnedUntouched)]);
        var movedUndo = store.TryUnpinSidebarThreadWithUndo(g1 with { IsPinned = true }, pinnedMoved)
            ?? throw new InvalidOperationException("Actual moved-row unpin receipt refused.");
        var untouchedUndo = store.TryUnpinSidebarThreadWithUndo(a with { IsPinned = true }, pinnedUntouched)
            ?? throw new InvalidOperationException("Actual unchanged-row unpin receipt refused.");
        var movedKey = "sidebar.passiveSettleReceipt:" + g1.ThreadId;
        var untouchedKey = "sidebar.passiveSettleReceipt:" + a.ThreadId;
        var untouchedToken = peer.ReadSetting(untouchedKey);
        Require(!string.IsNullOrEmpty(peer.ReadSetting(movedKey)) && !string.IsNullOrEmpty(untouchedToken) &&
            SameStates(initial) && Durable(document!), "real lifecycle receipts exist independently before the rank move");

        using (var fresh = Capture(g, firstOrder))
        {
            Require(peer.TryCommitSidebarGroupRankDrag(fresh, h) is null && SameStates(initial),
                "a different SQLite engine cannot consume another engine's rank capability");
            var changed = store.TryCommitSidebarGroupRankDrag(fresh, h);
            Require(changed is { Count: 3 } && changed[h1.ThreadId] == 20 && changed[g1.ThreadId] == 30 && changed[g2.ThreadId] == 40 &&
                ExactOrder(movedOrder) && ExactGlobalOrder(globalMoved) && ExactOtherFields(initial) && Durable(document!),
                "same-owner fresh G moves as a contiguous block past H, only three dense rank slots change");
            Require(peer.ReadSetting(movedKey) is null && peer.ReadSetting(untouchedKey) == untouchedToken,
                "rank UPDATE trigger retires only the moved row's old passive Undo token");
            Require(store.TryCommitSidebarGroupRankDrag(fresh, h) is null, "the accepted capability is single-use");
        }
        using (var reverse = Capture(g, movedOrder))
        {
            var changed = store.TryCommitSidebarGroupRankDrag(reverse, h);
            Require(changed is { Count: 3 } && SameStates(initial) && ExactOrder(firstOrder) && ExactGlobalOrder(globalInitial) && Durable(document!),
                "fresh reverse group movement restores exact ranks without modifying member order, other threads or drafts");
        }
        using (var cancelled = Capture(g, firstOrder))
        {
            cancelled.Dispose();
            Require(store.TryCommitSidebarGroupRankDrag(cancelled, h) is null && SameStates(initial),
                "disposing a cancelled pointer lease cannot be replayed");
        }
        // Exact rank ABA is intentionally insufficient to revive an Undo
        // receipt whose token was deleted by the first real rank UPDATE.
        Require(peer.ReadSetting(movedKey) is null && peer.ReadSetting(untouchedKey) == untouchedToken &&
            peer.TryUndoSidebarUnpin(movedUndo) is null && SameStates(initial),
            "reversed ranks do not resurrect moved-row passive Undo");
        Require(peer.TryUndoSidebarUnpin(untouchedUndo) == pinnedUntouched &&
            peer.ReadThreadUiStates()[a.ThreadId] == pinnedUntouched && peer.ReadSetting(untouchedKey) is null,
            "unchanged-row real passive Undo still works and consumes its own receipt");
        store.WriteThreadUiStates([KeyValuePair.Create(a.ThreadId, initial[a.ThreadId])]);
        Require(SameStates(initial) && ExactGlobalOrder(globalInitial) && Durable(document!),
            "fixture restores initial observable shelf and drafts after exercising surviving Undo");
        // The fold document is exact caller evidence, not permission
        // to omit a hidden member or to rewrite its rank or lifecycle.
        var gKey = new SidebarActiveGroupFoldKey(project, g);
        var hKey = new SidebarActiveGroupFoldKey(project, h);
        var gFoldRaw = SidebarActiveGroupFold.Change(null, Guid.Empty, gKey, true)
            ?? throw new InvalidOperationException("Create exact G fold.");
        peer.WriteSetting(SidebarActiveGroupFold.Key, gFoldRaw);
        Require(SidebarActiveGroupFold.TryRead(gFoldRaw, out var gFold), "actual persisted G fold");
        Require(TryCapture(g, ReadRows(firstOrder), ReadGlobal()) is null &&
            TryCapture(g, ReadRows(firstOrder), ReadGlobal(), gFold with { Collapsed = [] }) is null &&
            TryCapture(g, ReadRows(firstOrder).Where(row => row.ThreadId != g2.ThreadId).ToArray(), ReadGlobal(), gFold) is null &&
            SameStates(initial) && peer.ReadSetting(SidebarActiveGroupFold.Key) == gFoldRaw,
            "fold changed before capture, same-revision missing key and hidden-member omission all refuse");
        // Another settings writer may replace a valid group document while
        // reusing the old revision. That still changes the hidden group
        // membership and the meaning of a G-to-H move despite identical
        // individual/global ranks and the exact same fold document.
        var reassigned = SidebarActiveGroupDocument.Move(document, groupState.Revision, project,
            g2.ThreadId, g, null, h)
            ?? throw new InvalidOperationException("Peer creates alternate valid membership.");
        Require(SidebarActiveGroupDocument.TryRead(reassigned, out var reassignedState),
            "peer alternate membership is strictly valid");
        var sameRevisionRaw = reassigned.Replace(reassignedState.Revision.ToString("D"),
            groupState.Revision.ToString("D"), StringComparison.Ordinal);
        Require(SidebarActiveGroupDocument.TryRead(sameRevisionRaw, out var sameRevision) &&
            sameRevision.Revision == groupState.Revision &&
            sameRevision.Projects.Single().Members.Single(member => member.ThreadId == g2.ThreadId).GroupId == h,
            "peer same-revision document is strictly valid with different contiguous membership");
        peer.WriteSetting(SidebarActiveGroupDocument.Key, sameRevisionRaw);
        Require(TryCapture(g, ReadRows(firstOrder), ReadGlobal(), gFold) is null &&
            SameStates(initial) && ExactGlobalOrder(globalInitial) &&
            peer.ReadSetting(SidebarActiveGroupDocument.Key) == sameRevisionRaw &&
            peer.ReadSetting(SidebarActiveGroupFold.Key) == gFoldRaw && Durable(sameRevisionRaw),
            "old full grouping witness refuses a same-revision peer membership replacement before capture");
        using (var exactChangedMembership = TryCapture(g, ReadRows(firstOrder), ReadGlobal(), gFold, sameRevision))
            Require(exactChangedMembership is not null && SameStates(initial),
                "fresh exact witness proves alternate document itself is valid; no rank lease is committed");
        peer.WriteSetting(SidebarActiveGroupDocument.Key, document!);
        Require(SameStates(initial) && Durable(document!) && peer.ReadSetting(SidebarActiveGroupFold.Key) == gFoldRaw,
            "restore exact original membership and retain identical ranks before folded moves");
        var unknown = SidebarActiveGroupFold.Change(gFoldRaw, gFold.Revision,
            new SidebarActiveGroupFoldKey(project, Guid.NewGuid()), true)!;
        peer.WriteSetting(SidebarActiveGroupFold.Key, unknown);
        Require(SidebarActiveGroupFold.TryRead(unknown, out var unknownFold) &&
            TryCapture(g, ReadRows(firstOrder), ReadGlobal(), unknownFold) is null && SameStates(initial),
            "unknown same-project fold key cannot authorize a group move");
        peer.WriteSetting(SidebarActiveGroupFold.Key, gFoldRaw);
        using (var foldAba = Capture(g, firstOrder, gFold))
        {
            var changedFold = SidebarActiveGroupFold.Change(gFoldRaw, gFold.Revision, hKey, true)!;
            peer.WriteSetting(SidebarActiveGroupFold.Key, changedFold);
            peer.WriteSetting(SidebarActiveGroupFold.Key, gFoldRaw);
            Require(store.TryCommitSidebarGroupRankDrag(foldAba, h) is null && SameStates(initial) &&
                peer.ReadSetting(SidebarActiveGroupFold.Key) == gFoldRaw,
                "actual peer fold-document ABA cannot reuse the held native rank capability");
        }

        // Test both a collapsed source and collapsed target independently,
        // then both together. Each complete dense permutation and its reverse
        // must preserve the exact persisted fold bytes and outsider ranks.
        CheckFoldedMove(gFoldRaw, gFold);
        var expandedRaw = SidebarActiveGroupFold.Change(gFoldRaw, gFold.Revision, gKey, false)!;
        Require(SidebarActiveGroupFold.TryRead(expandedRaw, out var expandedFold), "real expanded fold revision");
        var hFoldRaw = SidebarActiveGroupFold.Change(expandedRaw, expandedFold.Revision, hKey, true)!;
        Require(SidebarActiveGroupFold.TryRead(hFoldRaw, out var hFold), "actual H-only folded document");
        peer.WriteSetting(SidebarActiveGroupFold.Key, hFoldRaw);
        CheckFoldedMove(hFoldRaw, hFold);
        var bothRaw = SidebarActiveGroupFold.Change(hFoldRaw, hFold.Revision, gKey, true)!;
        Require(SidebarActiveGroupFold.TryRead(bothRaw, out var both), "both groups folded");
        peer.WriteSetting(SidebarActiveGroupFold.Key, bothRaw);
        Require(TryCapture(g, ReadRows(firstOrder), ReadGlobal(), both with { Collapsed = both.Collapsed.Reverse().ToArray() }) is null &&
            SameStates(initial) && peer.ReadSetting(SidebarActiveGroupFold.Key) == bothRaw,
            "same revision and set but stale full fold key order cannot match the exact witness");
        CheckFoldedMove(bothRaw, both);

        // The actual peer project has a valid literal replacement-character
        // ID and an actual member in its own valid group. Its rank is still
        // outside this project's complete participant roster. The malformed
        // surrogate witness must not canonicalize to that persisted ID.
        var unicodeRaw = SidebarActiveGroupDocument.Move(document, groupState.Revision,
            peerProject, foreign.ThreadId, null, "Peer café \U0001F680", null)
            ?? throw new InvalidOperationException("Valid Unicode peer project grouping refused.");
        Require(SidebarActiveGroupDocument.TryRead(unicodeRaw, out var unicodeGroups) &&
            unicodeGroups.Projects.Any(owner => owner.ProjectId == peerProject &&
                owner.Members.Single().ThreadId == foreign.ThreadId),
            "valid persisted Unicode group document references the actual peer project and member");
        peer.WriteSetting(SidebarActiveGroupDocument.Key, unicodeRaw);
        using (var validUnicode = TryCapture(g, ReadRows(firstOrder), ReadGlobal(), both, unicodeGroups))
            Require(validUnicode is not null && SameStates(initial) && ExactGlobalOrder(globalInitial),
                "literal U+FFFD ID and supplementary Unicode group name obtain an exact real uncommitted lease");
        var malformedUnicode = unicodeGroups with
        {
            Projects = unicodeGroups.Projects.Select(owner => owner.ProjectId == peerProject
                ? owner with { ProjectId = peerProject.Replace("\uFFFD", "\uD800", StringComparison.Ordinal) }
                : owner).ToArray(),
        };
        Require(malformedUnicode.Revision == unicodeGroups.Revision &&
            malformedUnicode.Projects.Any(owner => owner.ProjectId.Contains('\uD800')) &&
            TryCapture(g, ReadRows(firstOrder), ReadGlobal(), both, malformedUnicode) is null &&
            SameStates(initial) && ExactGlobalOrder(globalInitial) && Durable(unicodeRaw) &&
            peer.ReadSetting(SidebarActiveGroupFold.Key) == bothRaw,
            "malformed same-revision surrogate ID cannot alias actual literal U+FFFD document or write ranks");
        peer.WriteSetting(SidebarActiveGroupDocument.Key, document!);
        Require(SameStates(initial) && Durable(document!) && peer.ReadSetting(SidebarActiveGroupFold.Key) == bothRaw,
            "fixture restores exact grouping after rejecting malformed canonical alias");
        // Frozen Sidebar.logic.test.ts:750: the top placeholder is not
        // a named target and must retain the first ordinary row as its bound.
        var topOrder = new[] { g1, g2, a, b, h1, c };
        var globalTop = new[] { g1, pin, g2, a, b, foreign, h1, settled, c };
        using (var staleTop = Capture(g, firstOrder, both))
        {
            var changedFold = SidebarActiveGroupFold.Change(bothRaw, both.Revision, hKey, false)!;
            peer.WriteSetting(SidebarActiveGroupFold.Key, changedFold);
            peer.WriteSetting(SidebarActiveGroupFold.Key, bothRaw);
            Require(store.TryCommitSidebarGroupRankDragAtTop(staleTop) is null && SameStates(initial) &&
                ExactGlobalOrder(globalInitial), "top marker uses same stale fold/ABA capability guard");
        }
        using (var top = Capture(g, firstOrder, both))
        {
            Require(store.TryCommitSidebarGroupRankDragAtTop(top) is { Count: 4 } changed &&
                changed[g1.ThreadId] == 0 && changed[g2.ThreadId] == 10 &&
                changed[a.ThreadId] == 20 && changed[b.ThreadId] == 30 &&
                ExactOrder(topOrder) && ExactGlobalOrder(globalTop) && ExactOtherFields(initial) &&
                Durable(document!) && peer.ReadSetting(SidebarActiveGroupFold.Key) == bothRaw,
                "top marker places complete group before first ordinary a, preserving exact pinned/foreign/settled slots and folds");
        }
        var topStates = peer.ReadThreadUiStates();
        using (var alreadyTop = Capture(g, topOrder, both))
            Require(store.TryCommitSidebarGroupRankDragAtTop(alreadyTop) is null && SameStates(topStates) &&
                ExactGlobalOrder(globalTop) && Durable(document!), "already-first group top move is a one-shot no-op");
        using (var belowH = Capture(g, topOrder, both))
            Require(store.TryCommitSidebarGroupRankDrag(belowH, h) is { Count: > 0 } &&
                ExactOrder(movedOrder) && ExactGlobalOrder(globalMoved), "normal header move remains independent of top route");
        using (var aboveH = Capture(g, movedOrder, both))
            Require(store.TryCommitSidebarGroupRankDrag(aboveH, h) is { Count: > 0 } &&
                ExactOrder(firstOrder) && ExactGlobalOrder(globalInitial) && SameStates(initial) &&
                Durable(document!) && peer.ReadSetting(SidebarActiveGroupFold.Key) == bothRaw,
                "normal reverse restores exact top transaction ranks, folds and member order");
        Console.WriteLine("native sidebar top rank witness accepted: exact first-row bound, top no-op and peer fold ABA refusal, dense outsider slots and normal header reversal");
        Console.WriteLine("native sidebar group rank transaction accepted: actual SQLite two-writer and ABA refusal, whole-group dense slot move and reverse, scoped rank writes and stale Undo retirement");
        Console.WriteLine("native sidebar folded rank witness accepted: same-revision membership replacement and malformed Unicode alias, stale-before-capture and fold ABA refused; complete hidden ranks move and reverse with exact fold, outsiders, drafts and Undo");

        void CheckFoldedMove(string raw, SidebarActiveGroupFoldState foldState)
        {
            // Create actual existing unpin capabilities for one changed row
            // and one unaffected singleton before the pointer lease. Folded
            // visibility cannot revive or retire unrelated receipt tokens.
            store.WriteThreadUiStates([KeyValuePair.Create(g1.ThreadId, pinnedMoved),
                KeyValuePair.Create(a.ThreadId, pinnedUntouched)]);
            var movedReceipt = store.TryUnpinSidebarThreadWithUndo(g1 with { IsPinned = true }, pinnedMoved)
                ?? throw new InvalidOperationException("Folded move receipt refused.");
            var untouchedReceipt = store.TryUnpinSidebarThreadWithUndo(a with { IsPinned = true }, pinnedUntouched)
                ?? throw new InvalidOperationException("Folded untouched receipt refused.");
            var token = peer.ReadSetting(untouchedKey);
            Require(!string.IsNullOrEmpty(peer.ReadSetting(movedKey)) && !string.IsNullOrEmpty(token) &&
                SameStates(initial) && peer.ReadSetting(SidebarActiveGroupFold.Key) == raw,
                "actual folded move preflight has complete ranks and live unrelated Undo");
            using (var move = Capture(g, firstOrder, foldState))
            {
                var written = store.TryCommitSidebarGroupRankDrag(move, h);
                Require(written is { Count: 3 } && written[h1.ThreadId] == 20 &&
                    written[g1.ThreadId] == 30 && written[g2.ThreadId] == 40 &&
                    ExactOrder(movedOrder) && ExactGlobalOrder(globalMoved) && ExactOtherFields(initial) &&
                    peer.ReadSetting(SidebarActiveGroupFold.Key) == raw && Durable(document!) &&
                    peer.ReadSetting(movedKey) is null && peer.ReadSetting(untouchedKey) == token,
                    "folded rank transaction moves complete hidden block, only changed rank tokens retire");
            }
            using (var reverse = Capture(g, movedOrder, foldState))
                Require(store.TryCommitSidebarGroupRankDrag(reverse, h) is { Count: 3 } &&
                    ExactOrder(firstOrder) && ExactGlobalOrder(globalInitial) && SameStates(initial) &&
                    peer.ReadSetting(SidebarActiveGroupFold.Key) == raw && Durable(document!),
                    "folded reverse restores exact global ranks without touching fold document");
            Require(peer.TryUndoSidebarUnpin(movedReceipt) is null && SameStates(initial) &&
                peer.ReadSetting(untouchedKey) == token && peer.TryUndoSidebarUnpin(untouchedReceipt) == pinnedUntouched,
                "folded rank ABA cannot revive moved Undo, untouched Undo actually restores");
            store.WriteThreadUiStates([KeyValuePair.Create(a.ThreadId, initial[a.ThreadId])]);
            Require(SameStates(initial) && peer.ReadSetting(SidebarActiveGroupFold.Key) == raw && Durable(document!),
                "fixture restores exact shelf after surviving folded-case Undo");
        }

        ThreadRecord Make(string title) => store.CreateThread(project, "Fixture", title, Selection);
        string AddGroup(string raw, string id, string name)
        {
            Require(SidebarActiveGroupDocument.TryRead(raw, out var rev), "exact current group revision");
            return SidebarActiveGroupDocument.Move(raw, rev.Revision, project, id, null, name, null)
                ?? throw new InvalidOperationException("Fixture group construction refused.");
        }
        SidebarSnoozeTarget[] ReadRows(ThreadRecord[] order)
        {
            var state = peer.ReadThreadUiStates();
            return order.Select(thread => new SidebarSnoozeTarget(thread.ThreadId, project,
                thread.Status, thread.LastActivityAt, state[thread.ThreadId])).ToArray();
        }
        SqliteOrchestrationEngine.SidebarGroupRankDrag? TryCapture(Guid source, SidebarSnoozeTarget[] rows,
            SqliteOrchestrationEngine.SidebarGroupRankOrderEntry[] global, SidebarActiveGroupFoldState? fold = null,
            SidebarActiveGroupState? groups = null) =>
            store.CaptureSidebarGroupRankDrag(project, root, groups ?? groupState, source, rows, global,
                fold?.Revision ?? Guid.Empty, fold?.Collapsed ?? []);
        SqliteOrchestrationEngine.SidebarGroupRankDrag Capture(Guid source, ThreadRecord[] order, SidebarActiveGroupFoldState? fold = null) =>
            TryCapture(source, ReadRows(order), ReadGlobal(), fold)
                ?? throw new InvalidOperationException("Fresh exact group rank capture unexpectedly refused.");
        SqliteOrchestrationEngine.SidebarGroupRankOrderEntry[] ReadGlobal()
        {
            // Match the actual cold workspace startup projection, not an
            // order invented in the fixture by sorting the active shelf.
            var state = peer.ReadThreadUiStates();
            return peer.ListThreads().OrderBy(thread => state.GetValueOrDefault(thread.ThreadId)?.SortIndex ?? int.MaxValue)
                .Select(thread => new SqliteOrchestrationEngine.SidebarGroupRankOrderEntry(
                    thread.ThreadId, state.GetValueOrDefault(thread.ThreadId)?.SortIndex)).ToArray();
        }
        bool ExactGlobalOrder(ThreadRecord[] expected) =>
            ReadGlobal().Select(row => row.ThreadId).SequenceEqual(expected.Select(thread => thread.ThreadId));
        bool SameStates(IReadOnlyDictionary<string, ThreadUiState> expected)
        {
            var actual = peer.ReadThreadUiStates();
            return actual.Count == expected.Count && expected.All(pair => actual.GetValueOrDefault(pair.Key) == pair.Value);
        }
        bool ExactOtherFields(IReadOnlyDictionary<string, ThreadUiState> expected)
        {
            var actual = peer.ReadThreadUiStates();
            return actual.Count == expected.Count && expected.All(pair => actual.GetValueOrDefault(pair.Key) is { } value &&
                (firstOrder.Any(thread => thread.ThreadId == pair.Key) ? (value with { SortIndex = pair.Value.SortIndex }) == pair.Value : value == pair.Value));
        }
        bool ExactOrder(ThreadRecord[] expected)
        {
            var actual = peer.ReadThreadUiStates();
            return firstOrder.OrderBy(thread => actual[thread.ThreadId].SortIndex).Select(thread => thread.ThreadId)
                .SequenceEqual(expected.Select(thread => thread.ThreadId));
        }
        bool Durable(string expectedDocument) => peer.ReadSetting(SidebarActiveGroupDocument.Key) == expectedDocument &&
            peer.ReadSetting("project.location:" + project) == root && peer.ReadSetting("project.location:" + peerProject) == peerRoot &&
            peer.ReadComposerQueue().Count == 0 && all.All(thread => peer.GetThread(thread.ThreadId)?.Turns.Count == 0 &&
                peer.ReadComposerDraft(thread.ThreadId) == "draft:" + thread.Title);
    }
}
