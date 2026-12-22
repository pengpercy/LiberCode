using LiberCode.Core.Composer;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LinuxMicrophonePreferenceTests
{
    [Fact]
    public void AbsenceExplicitDefaultAndMalformedAreDifferent()
    {
        var absent = LinuxMicrophonePreferences.Decode(null);
        var selected = LinuxMicrophonePreferences.Decode(LinuxMicrophonePreferences.EncodeSystemDefault());
        Assert.Equal(LinuxMicrophonePreferenceKind.Absent, absent.Kind);
        Assert.True(absent.CanUseSystemDefault);
        Assert.Equal(LinuxMicrophonePreferenceKind.SystemDefault, selected.Kind);
        Assert.True(selected.CanUseSystemDefault);
        foreach (var bad in new[] { "", "default", "v2:anything", new string('x', 513) })
        {
            var malformed = LinuxMicrophonePreferences.Decode(bad);
            Assert.Equal(LinuxMicrophonePreferenceKind.Invalid, malformed.Kind);
            Assert.False(malformed.CanUseSystemDefault);
        }
    }

    [Fact]
    public void DeviceLabelsRoundTripSanitizedWithoutWeakeningStableId()
    {
        var stored = LinuxMicrophonePreferences.EncodeDevice(new(new("UsbMic", 7), " USB\nMic\u202e Ü😀 "));
        var saved = LinuxMicrophonePreferences.Decode(stored);
        Assert.Equal(LinuxMicrophonePreferenceKind.Device, saved.Kind);
        Assert.Equal(new LinuxMicrophone(new("UsbMic", 7), "USBMic Ü😀"), saved.Device);
        Assert.False(saved.CanUseSystemDefault);
        Assert.Null(LinuxMicrophonePreferences.EncodeDevice(new(new("invalid,card", 0), "USB")));
        Assert.Null(LinuxMicrophonePreferences.EncodeDevice(new(new("UsbMic", -1), "USB")));
        Assert.Equal(LinuxMicrophonePreferenceKind.Invalid,
            LinuxMicrophonePreferences.Decode(stored!.Replace(":7:", ":007:", StringComparison.Ordinal)).Kind);
    }

    [Fact]
    public void ReplayedPreferenceCannotOverwriteLaterIdenticalDevice()
    {
        using var scratch = new TemporaryDatabase();
        var path = System.IO.Path.Combine(scratch.Directory.FullName, "voice.sqlite");
        using var first = new SqliteOrchestrationEngine(path);
        using var second = SqliteOrchestrationEngine.OpenCurrentSchema(path);
        var aRequest = LinuxMicrophonePreferences.EncodeDevice(new(new("UsbMic", 2), "USB Mic"))!;
        var bRequest = LinuxMicrophonePreferences.EncodeSystemDefault();

        Assert.Null(first.ReadLinuxMicrophonePreference());
        var a = first.TryWriteLinuxMicrophonePreference(null, aRequest);
        Assert.NotNull(a);
        Assert.Equal(a, second.ReadLinuxMicrophonePreference());
        var b = second.TryWriteLinuxMicrophonePreference(a, bRequest);
        Assert.NotNull(b);
        Assert.Null(first.TryWriteLinuxMicrophonePreference(a, LinuxMicrophonePreferences.EncodeDevice(new(new("Peer", 0), "Peer mic"))!));
        var aLater = second.TryWriteLinuxMicrophonePreference(b, aRequest);
        Assert.NotNull(aLater);
        Assert.NotEqual(a, aLater);
        Assert.Equal(LinuxMicrophonePreferences.Decode(a), LinuxMicrophonePreferences.Decode(aLater));
        Assert.Null(first.TryWriteLinuxMicrophonePreference(a, bRequest));
        Assert.Null(first.TryWriteLinuxMicrophonePreference(aLater, aRequest));
        Assert.Null(first.TryWriteLinuxMicrophonePreference(aLater, "unknown v1 data"));
        Assert.Equal(aLater, second.ReadLinuxMicrophonePreference());
        Assert.Null(second.ReadSetting("unrelated.setting.key"));
    }

    private sealed class TemporaryDatabase : IDisposable
    {
        public DirectoryInfo Directory { get; } = System.IO.Directory.CreateTempSubdirectory("libercode-mic-preference-");
        public void Dispose() => Directory.Delete(recursive: true);
    }
}
