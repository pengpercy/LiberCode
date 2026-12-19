using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LinuxDictationMicrophonesTests
{
    private const string BuiltIn = "00-00: Built-in Mic : Internal PCM : playback 1 : capture 1\n";
    private const string Usb = "03-00: USB Mic (Live) : USB PCM : capture 1\n";
    private const string Speaker = "09-01: Speaker : HDMI PCM : playback 1\n";
    private const string Default = "System default";
    private static LinuxMicrophone InventorySaved() => new(new("UsbMic", 0), "USB Mic");

    [Fact]
    public void KnownInventoryPreservesSavedIdentityAcrossPendingAnonymousLiveAndRemoval()
    {
        var saved = InventorySaved();
        var pending = LinuxDictationMicrophones.Project(LinuxMicrophoneInventory.Checking, saved, Default);
        Assert.False(pending.IsEnabled);
        Assert.Equal("USB Mic", pending.Selected.Label);
        Assert.False(pending.IsPreferredTargetAvailable);

        var anonymous = LinuxDictationMicrophones.Project(Parse(Usb, _ => null), saved, Default);
        Assert.True(anonymous.IsEnabled);
        Assert.Equal(saved.Id, anonymous.Selected.Id);
        Assert.Equal("USB Mic", anonymous.Selected.Label);
        Assert.Contains(anonymous.Selected, anonymous.Options);
        Assert.False(anonymous.IsPreferredTargetAvailable);

        var live = LinuxDictationMicrophones.Project(Parse(BuiltIn + Usb + Speaker, index => index switch
        {
            0 => "BuiltIn\n",
            3 => "UsbMic\n",
            9 => "Speaker\n",
            _ => null
        }), saved, Default);
        Assert.Equal("USB Mic (Live)", live.Selected.Label);
        Assert.True(live.IsPreferredTargetAvailable);
        Assert.DoesNotContain(live.Options, option => option.Id?.Card == "Speaker");

        var removed = LinuxDictationMicrophones.Project(Parse(BuiltIn, _ => "BuiltIn"), saved, Default);
        Assert.Equal(Default, removed.Selected.Label);
        Assert.False(removed.IsPreferredTargetAvailable);
        Assert.Equal("USB Mic", saved.Label);
        Assert.True(LinuxDictationMicrophones.Project(Parse(BuiltIn, _ => "BuiltIn"), null, Default).IsPreferredTargetAvailable);
    }

    [Theory]
    [InlineData("00-00: a : b : capture 1\n00-00: c : d : playback 1\n", "Valid")]
    [InlineData("00-00: a : b : capture 1\n03-00: c : d : playback 1\n", "Duplicate")]
    [InlineData("00-00: a : b : capture 1\n", "name\nother")]
    [InlineData("00-00: a : b : capture 1\n", "bad,name")]
    [InlineData("00-00: a : b : capture 1", "Clipped")]
    [InlineData("00-00: a : b : capture 1 : capture 1\n", "Valid")]
    public void InvalidAmbiguousOrClippedSnapshotCannotHideSavedDevice(string pcm, string card)
    {
        var result = Parse(pcm, _ => card);
        Assert.Equal(LinuxMicrophoneInventoryStatus.Incomplete, result.Status);
        Assert.Empty(result.Devices);
        Assert.Equal("USB Mic", LinuxDictationMicrophones.Project(result, InventorySaved(), Default).Selected.Label);
    }

    [Fact]
    public void IncompleteReadDoesNotRequestCardIdentityAndReaderErrorsFailClosed()
    {
        using var pending = new StringReader(BuiltIn);
        var result = LinuxDictationMicrophones.Parse(pending, _ => throw new InvalidOperationException(), false);
        Assert.Equal(LinuxMicrophoneInventoryStatus.Incomplete, result.Status);
        Assert.Equal(LinuxMicrophoneInventoryStatus.Incomplete,
            Parse(BuiltIn, _ => throw new IOException()).Status);
    }

    private static LinuxMicrophoneInventory Parse(string text, Func<int, string?> card)
    {
        using var reader = new StringReader(text);
        return LinuxDictationMicrophones.Parse(reader, card, listingIsComplete: true);
    }
}
