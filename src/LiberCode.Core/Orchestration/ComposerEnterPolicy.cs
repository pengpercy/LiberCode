namespace LiberCode.Core.Orchestration;

public enum ComposerEnterAction
{
    NativeEditor,
    AcceptSuggestion,
    Suppress,
    Send
}

/// <summary>Arbitrates Enter without taking ownership of native IME composition.</summary>
public static class ComposerEnterPolicy
{
    public static ComposerEnterAction Decide(bool imeOwnsKey, bool plainEnter, bool matchesSendShortcut,
        bool completionOpen, bool hasSuggestion, bool hasContent)
    {
        if (imeOwnsKey) return ComposerEnterAction.NativeEditor;
        if (completionOpen && plainEnter)
        {
            if (hasSuggestion) return ComposerEnterAction.AcceptSuggestion;
            // A popup with no matches must not accidentally submit. In a
            // modifier-to-send mode native plain Enter still inserts a newline.
            if (matchesSendShortcut) return ComposerEnterAction.Suppress;
        }
        return matchesSendShortcut && hasContent ? ComposerEnterAction.Send : ComposerEnterAction.NativeEditor;
    }
}
