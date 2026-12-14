namespace LiberCode.Core.Orchestration;

/// <summary>Text only; no skill directory, loading, or execution.</summary>
public static class CodexArtifactTemplateDraft
{
    public static string? Append(string draft, TranscriptMarkdown.CodexArtifactCard template)
    {
        // Upstream uses ECMAScript whitespace for both the existing-suffix
        // check and the boundary. Do not trim or normalize the authored text.
        static bool Space(char c) => c == '\ufeff' || c != '\u0085' && char.IsWhiteSpace(c);

        var name = template.SkillName;
        if (draft.Length > ComposerSubmissionValidator.ProviderTurnLimit ||
            name is null or { Length: > 128 } ||
            !name.StartsWith("artifact-template-", StringComparison.Ordinal) ||
            !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return null;

        var skill = "$" + name;
        var prompt = template.Kind switch
        {
            "document" => $"Create a document using this {skill} about…",
            "presentation" => $"Create a presentation using the {skill} template about…",
            "spreadsheet" => $"Create a spreadsheet using this {skill} about…",
            "site" => $"Create a Site using this {skill} about…",
            "google-docs" => $"Create a Google Doc using this {skill} about…",
            "google-slides" => $"Create a Google Slides presentation using this {skill} about…",
            "google-sheets" => $"Create a Google Sheet using this {skill} about…",
            "image" => $"Create an image using this {skill} of…",
            "email" => $"Draft an email using this {skill} about…",
            "slack" => $"Draft a Slack message using this {skill} about…",
            _ => null,
        };
        if (prompt is null) return null;

        var end = draft.Length;
        while (end > 0 && Space(draft[end - 1])) end--;
        var start = end - prompt.Length;
        if (start >= 0 && (start == 0 || Space(draft[start - 1])) &&
            draft.AsSpan(start, prompt.Length).SequenceEqual(prompt.AsSpan()))
            return draft;

        var separator = draft.Length > 0 && !Space(draft[^1]) ? " " : "";
        return draft.Length <= ComposerSubmissionValidator.ProviderTurnLimit - prompt.Length - separator.Length
            ? draft + separator + prompt : null;
    }
}
