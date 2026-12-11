using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void SeedOpenNewPromptDraft()
    {
        Check(otherWindowWins: false);
        Check(otherWindowWins: true);

        static void Check(bool otherWindowWins)
        {
            var temporary = Directory.CreateTempSubdirectory("libercode-new-prompt-draft-review-");
            try
            {
                var path = temporary.CreateSubdirectory("selected-project").FullName;
                var siblingPath = temporary.CreateSubdirectory("unrelated-project").FullName;
                var db = Path.Combine(temporary.FullName, "workspace.db");
                var selection = new ModelSelection("draft-source-fixture", ProviderDriverKind.Codex, "fake", "");
                using var store = new SqliteOrchestrationEngine(db);
                store.WriteSetting("project.location:selected", path);
                store.WriteSetting("project.location:sibling", siblingPath);
                var active = store.CreateThread("selected", "Selected", "Existing conversation", selection);
                var witness = store.CreateThread("sibling", "Sibling", "Unrelated conversation", selection);
                var beforeThread = store.AppendTurn(active.ThreadId, "known message", "known reply", selection);
                store.WriteComposerDraft(active.ThreadId, "Existing conversation draft, not the new draft.");
                store.WriteComposerDraft(witness.ThreadId, "Unrelated conversation draft.");
                store.WriteNewThreadDraft("sibling", "Unrelated new draft.", null);
                var preferences = new NewThreadDraftPreferences(path, null, selection, null, false, null, false);
                // An empty, already-openable draft has a genuine local choice
                // and therefore has a durable row before the incoming prompt.
                Require(store.WriteNewThreadDraft("selected", "", null, preferences) is not null,
                    "the selected local project already has an empty saved new-draft slot");
                var provider = new ProviderInstanceInfo(selection.InstanceId, selection.Driver, "Offline fixture", "", true, true,
                    [new(selection.ModelId, "Fixture model", selection.Driver, [], "")]);
                var driver = new SeedNewPromptOfflineWitness();
                var type = typeof(MainWindowViewModel);
                const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Instance;
                var workspace = new MainWindowViewModel(store, staticPreview: false);
                AttachFake(workspace);
                workspace.ActiveThread = store.GetThread(active.ThreadId);
                workspace.OpenNewThreadCommand.Execute(null);
                var flyout = new WorkspaceFlyout { DataContext = workspace };
                var window = new Window { Width = 840, Height = 660, Content = flyout };
                window.Show();
                try
                {
                    Pump(160);
                    Require(workspace.IsNewThreadOpen && workspace.NewThreadProject?.Id == "selected" &&
                        workspace.NewThreadPrompt.Length == 0, "this is the already-open empty local new-conversation draft");
                    var review = flyout.FindControl<Button>("ReviewNewThreadPromptShare");
                    Require(review is not null && review.IsEffectivelyVisible && review.IsEffectivelyEnabled,
                        "the actual new-conversation flyout has an explicit incoming-prompt review action");
                    var draftId = typeof(NewThreadDraftState).GetProperty("DraftId");
                    Require(draftId is not null, "the durable opened draft identity is separate from its changing write revision");
                    var previous = store.ReadNewThreadDraft("selected")!;
                    var stableId = (string?)draftId!.GetValue(previous);
                    Require(!string.IsNullOrWhiteSpace(stableId), "the open empty draft already has a stable identifier");
                    Click(window, review!);
                    for (var tick = 0; tick < 40 && !window.OwnedWindows.Any(owned => owned.IsVisible); tick++) Pump(20);
                    var dialog = window.OwnedWindows.Single(owned => owned.IsVisible);
                    T Find<T>(string name) where T : Control => dialog.GetVisualDescendants().OfType<T>()
                        .Single(control => control.Name == name);
                    var link = Find<TextBox>("PromptShareLink");
                    var preview = Find<Button>("PromptSharePreview");
                    var body = Find<TextBox>("PromptShareBody");
                    var apply = Find<Button>("PromptShareApply");
                    const string text = "Read the playbook. ";
                    // Do not use PromptShareLink.Create: the current ordinary
                    // sharing generator intentionally normalizes trailing space.
                    link.Text = "https://app.t3.codes/new?prompt=" + Uri.EscapeDataString(text) +
                        "&provider=discarded&model=discarded&project=foreign%2Ffixture";
                    Click(dialog, preview);
                    Require(body.Text == text && apply.IsEnabled && store.ReadNewThreadDraft("selected")!.Body == "",
                        "an explicit inert review shows the exact incoming text but does not yet apply or route it");

                    const string otherAuthorsDraft = "This draft was just written in another window.";
                    if (otherWindowWins)
                    {
                        using var other = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                        Require(other.WriteNewThreadDraft("selected", otherAuthorsDraft, previous.Revision, previous.Preferences) is not null,
                            "a second independent SQLite connection wins before the user applies the reviewed prompt");
                    }
                    Click(dialog, apply);
                    using var reopened = SqliteOrchestrationEngine.OpenCurrentSchema(db);
                    var saved = reopened.ReadNewThreadDraft("selected")!;
                    Require(Equals(draftId.GetValue(saved), stableId) &&
                        saved.Body == (otherWindowWins ? otherAuthorsDraft : text) &&
                        saved.Preferences?.Location == path && saved.Preferences?.Selection == selection &&
                        saved.Preferences?.WorkspaceOverride == false,
                        "apply either keeps the exact empty draft identity and trailing space, or atomically refuses to overwrite the other window");
                    if (otherWindowWins)
                        Require(dialog.IsVisible && workspace.NewThreadPrompt != text, "conflict keeps the reviewed value unapplied");
                    else Require(!dialog.IsVisible && workspace.IsNewThreadOpen && workspace.NewThreadPrompt == text,
                        "successful apply stays in the same new-conversation editor instead of sending or opening a thread");

                    var restarted = new MainWindowViewModel(reopened, staticPreview: false);
                    try
                    {
                        AttachFake(restarted);
                        restarted.ActiveThread = reopened.GetThread(active.ThreadId);
                        restarted.OpenNewThreadCommand.Execute(null);
                        Require(restarted.NewThreadPrompt == (otherWindowWins ? otherAuthorsDraft : text) &&
                            Equals(draftId.GetValue(reopened.ReadNewThreadDraft("selected")!), stableId),
                            "a freshly constructed native editor restores the same stable local draft");
                    }
                    finally { type.GetMethod("CloseOrchestration", hidden)!.Invoke(restarted, []); }

                    Require(reopened.ListThreads().Count == 2 &&
                        reopened.GetThread(active.ThreadId)!.Turns.Single().TurnId == beforeThread.TurnId &&
                        reopened.GetThread(witness.ThreadId)!.Turns.Count == 0 &&
                        reopened.ReadComposerDraft(active.ThreadId) == "Existing conversation draft, not the new draft." &&
                        reopened.ReadComposerDraft(witness.ThreadId) == "Unrelated conversation draft." &&
                        reopened.ReadNewThreadDraft("sibling")?.Body == "Unrelated new draft." &&
                        driver.Calls == 0 && reopened.ReadComposerQueue().Count == 0,
                        "no provider, new thread, existing conversation draft, neighboring project, or queue was used by prompt review");
                }
                finally
                {
                    foreach (var child in window.OwnedWindows.ToArray()) child.Close();
                    window.Close();
                    type.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []);
                }

                void AttachFake(MainWindowViewModel target)
                {
                    type.GetProperty(nameof(MainWindowViewModel.Providers))!.SetValue(target, new[] { provider });
                    var router = (ProviderRouter)type.GetField("_providerRouter", hidden)!.GetValue(target)!;
                    ((Dictionary<ProviderDriverKind, IStreamingProviderDriver>)typeof(ProviderRouter)
                        .GetField("_drivers", hidden)!.GetValue(router)!)[selection.Driver] = driver;
                }
            }
            finally { temporary.Delete(recursive: true); }
        }
    }

    private sealed class SeedNewPromptOfflineWitness : IStreamingProviderDriver
    {
        public int Calls { get; private set; }
        public ProviderDriverKind Kind => ProviderDriverKind.Codex;
        public string DisplayName => "Offline prompt review fixture";
        public Task<ProviderInstanceInfo> ProbeAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("A local prompt review must not contact the provider.");
        }
        public IAsyncEnumerable<ProviderStreamEvent> ExecuteTurnAsync(ProviderTurnRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("A local prompt review must never send a turn.");
        }
    }
}
