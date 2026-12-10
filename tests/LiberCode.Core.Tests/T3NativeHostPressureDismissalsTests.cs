using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeHostPressureDismissalsTests
{
    private const string Studio = "fixture-studio";
    private static readonly DateTimeOffset Start = DateTimeOffset.FromUnixTimeMilliseconds(5_000);

    [Fact]
    public void AnObservedClearEndsOnlyThatKindEvenWhileAnotherKindRemains()
    {
        var dismissals = new HostPressureDismissals();
        const HostPressureKind both = HostPressureKind.Cpu | HostPressureKind.Memory;
        dismissals.Hide(Studio, both, until: null);
        dismissals.Observe([(Studio, both)], Start.AddHours(48));
        Assert.Equal(HostPressureKind.None, dismissals.Visible(Studio, both, Start.AddHours(48)));

        dismissals.Observe([(Studio, HostPressureKind.Memory)], Start.AddHours(49));
        dismissals.Observe([(Studio, both)], Start.AddHours(50));
        Assert.Equal(HostPressureKind.Cpu, dismissals.Visible(Studio, both, Start.AddHours(50)));
    }

    [Fact]
    public void AOneHourHideEndsAtTheExactDeadlineEvenIfMoreSamplesHaveNotArrived()
    {
        var dismissals = new HostPressureDismissals();
        var deadline = Start.AddHours(1);
        dismissals.Hide(Studio, HostPressureKind.Cpu, deadline);
        Assert.Equal(HostPressureKind.None, dismissals.Visible(Studio, HostPressureKind.Cpu, deadline.AddMilliseconds(-1)));
        Assert.Equal(HostPressureKind.Cpu, dismissals.Visible(Studio, HostPressureKind.Cpu, deadline));
    }

    [Fact]
    public void NewKindRemainsVisibleAndItsTimedHideDoesNotReplaceTheEarlierOne()
    {
        var dismissals = new HostPressureDismissals();
        const HostPressureKind both = HostPressureKind.Cpu | HostPressureKind.Disk;
        dismissals.Hide(Studio, HostPressureKind.Cpu, until: null);
        dismissals.Observe([(Studio, both)], Start);
        Assert.Equal(HostPressureKind.Disk, dismissals.Visible(Studio, both, Start));
        Assert.Equal(both, dismissals.Visible("another-host", both, Start));

        var deadline = Start.AddHours(1);
        dismissals.Hide(Studio, HostPressureKind.Disk, deadline);
        dismissals.Observe([(Studio, both)], deadline);
        Assert.Equal(HostPressureKind.Disk, dismissals.Visible(Studio, both, deadline));
    }
}
