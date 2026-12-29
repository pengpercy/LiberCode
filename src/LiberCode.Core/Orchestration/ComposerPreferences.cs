namespace LiberCode.Core.Orchestration;

public enum ComposerSendShortcut
{
    Enter,
    ModifierForMultiline,
    ModifierAlways
}

public enum ComposerFollowUp
{
    Queue,
    Steer
}

/// <summary>Device-local preferences; keys and stored values do not depend on the UI language.</summary>
public sealed record ComposerPreferences(
    ComposerSendShortcut SendShortcut = ComposerSendShortcut.Enter,
    ComposerFollowUp FollowUp = ComposerFollowUp.Steer,
    bool ShowEffort = true,
    bool ExpandToolDetails = false,
    string VoiceLanguage = "auto",
    bool ShowSkillsInSlashMenu = true,
    bool HideSuccessfulTools = false,
    bool HoldLocalDictation = false,
    bool ContinueMarkdownLists = true,
    bool ParagraphResponseStreaming = false)
{
    private const string SendKey = "client.composer.sendShortcut";
    private const string FollowUpKey = "client.composer.followUp";
    private const string EffortKey = "client.composer.showEffort";
    private const string SlashSkillsKey = "client.composer.showSkillsInSlashMenu";
    private const string DetailsKey = "client.composer.expandToolDetails";
    private const string HideSuccessfulToolsKey = "client.composer.hideSuccessfulTools";
    private const string HoldLocalDictationKey = "client.composer.holdLocalDictation";
    private const string ContinueMarkdownListsKey = "client.composer.continueMarkdownLists";
    private const string ParagraphResponseStreamingKey = "client.composer.paragraphResponseStreaming";
    private const string VoiceLanguageKey = "client.composer.voiceLanguage";

    public bool RequiresSendModifier(string? prompt) =>
        SendShortcut == ComposerSendShortcut.ModifierAlways ||
        (SendShortcut == ComposerSendShortcut.ModifierForMultiline &&
         prompt is not null && (prompt.Contains('\n') || prompt.Contains('\r')));

    public ComposerFollowUp ResolveFollowUp(bool acceptsSteer, bool hasLiveRun) =>
        FollowUp == ComposerFollowUp.Steer && acceptsSteer && hasLiveRun
            ? ComposerFollowUp.Steer
            : ComposerFollowUp.Queue;

    public static ComposerPreferences Read(Func<string, string?> read) => new(
        read(SendKey) switch
        {
            "mod-enter" => ComposerSendShortcut.ModifierAlways,
            "mod-enter-multiline" => ComposerSendShortcut.ModifierForMultiline,
            _ => ComposerSendShortcut.Enter
        },
        read(FollowUpKey) == "queue" ? ComposerFollowUp.Queue : ComposerFollowUp.Steer,
        bool.TryParse(read(EffortKey), out var effort) ? effort : true,
        bool.TryParse(read(DetailsKey), out var details) && details,
        Composer.LocalDictationLanguage.Normalize(read(VoiceLanguageKey)),
        !bool.TryParse(read(SlashSkillsKey), out var skills) || skills,
        bool.TryParse(read(HideSuccessfulToolsKey), out var hide) && hide,
        bool.TryParse(read(HoldLocalDictationKey), out var hold) && hold,
        !bool.TryParse(read(ContinueMarkdownListsKey), out var lists) || lists,
        bool.TryParse(read(ParagraphResponseStreamingKey), out var paragraphs) && paragraphs);

    public IReadOnlyList<(string Key, string Value)> StorageEntries() =>
    [
        (SendKey, SendShortcut switch
        {
            ComposerSendShortcut.ModifierAlways => "mod-enter",
            ComposerSendShortcut.ModifierForMultiline => "mod-enter-multiline",
            _ => "enter"
        }),
        (FollowUpKey, FollowUp == ComposerFollowUp.Steer ? "steer" : "queue"),
        (EffortKey, ShowEffort ? "true" : "false"),
        (SlashSkillsKey, ShowSkillsInSlashMenu ? "true" : "false"),
        (DetailsKey, ExpandToolDetails ? "true" : "false"),
        (HideSuccessfulToolsKey, HideSuccessfulTools ? "true" : "false"),
        (VoiceLanguageKey, Composer.LocalDictationLanguage.Normalize(VoiceLanguage)),
        (HoldLocalDictationKey, HoldLocalDictation ? "true" : "false"),
        (ContinueMarkdownListsKey, ContinueMarkdownLists ? "true" : "false"),
        (ParagraphResponseStreamingKey, ParagraphResponseStreaming ? "true" : "false")
    ];
}
