using System.Globalization;
using LiberCode.Core.Composer;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    private string? _userPromptLinkSource;
    private string? _userPromptLink;

    // New local turns retain the time of submission independently of settlement.
    // Older rows without a start time retain their original timestamp.
    private string UserMessageTimestampSource => Record.Execution?.UserMessageAt is { } submitted
        ? submitted.ToString("O", CultureInfo.InvariantCulture)
        : Record.Timestamp.Contains('T') ? Record.Timestamp
        : Record.WorkLog?.StartedAt is { Length: > 0 } started ? started : Record.Timestamp;

    public string UserMessageTimestamp => TimelineWorkText.Timestamp(UserMessageTimestampSource);
    public string UserMessageTimestampTooltip => TimelineWorkText.TimestampTooltip(UserMessageTimestampSource);
    public bool CanCopyUserMessage => !IsAgentWake && !string.IsNullOrWhiteSpace(Record.UserMessage);
    public bool CanCopyUserPromptLink => GetUserPromptLink() is not null;

    internal string? GetUserPromptLink()
    {
        if (!CanCopyUserMessage) return null;
        var source = Record.UserMessage;
        if (!string.Equals(_userPromptLinkSource, source, StringComparison.Ordinal))
        {
            _userPromptLink = PromptShareLink.Create(source);
            _userPromptLinkSource = source;
        }
        return _userPromptLink;
    }
}
