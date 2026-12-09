using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CursorWorkerDeliveryProjectionTests
{
    private const string Owner = "fixture-agent";
    private const string Receipt = "00112233445566778899aabbccddeeff";

    [Theory]
    [InlineData(ProviderStreamEventKind.SessionIdentity, Owner, Receipt, false)]
    [InlineData(ProviderStreamEventKind.Error, Owner, Receipt, false)]
    [InlineData(ProviderStreamEventKind.PromptAccepted, Owner, "00000000000000000000000000000000", false)]
    [InlineData(ProviderStreamEventKind.PromptAccepted, Owner, "00112233-4455-6677-8899-aabbccddeeff", false)]
    [InlineData(ProviderStreamEventKind.PromptAccepted, "fixture-peer", Receipt, false)]
    [InlineData(ProviderStreamEventKind.PromptAccepted, Owner, Receipt, true)]
    public void OnlyScopedPostSendReceiptCountsAsDelivery(ProviderStreamEventKind kind,
        string reportedOwner, string receipt, bool expected)
    {
        var eventFrame = new ProviderStreamEvent(kind, reportedOwner, PromptReceiptId: receipt);
        Assert.Equal(expected, ProviderPromptDelivery.IsConfirmed(ProviderDriverKind.Cursor, Owner, eventFrame));
    }
}
