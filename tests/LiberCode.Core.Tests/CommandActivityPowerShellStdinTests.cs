using LiberCode.Core.Orchestration;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class CommandActivityPowerShellStdinTests(ITestOutputHelper output)
{
    // Frozen packages/client-runtime/src/work-log/commandLabel.test.ts:45.
    // All values are inert presentation strings. No process is started,
    // no shell input or stdin is read, and no provider or filesystem is used.
    [Fact]
    public void FrozenPowerShellStdinMarkersHaveNoProgramLabel()
    {
        Assert.Equal("pwsh", CommandActivityProgram.FromCommand("pwsh -Command \"Get-Date\""));
        Assert.Equal("powershell", CommandActivityProgram.FromCommand("powershell -File build.ps1"));
        Assert.Equal("powershell.exe", CommandActivityProgram.FromCommand("powershell.exe -NoProfile"));
        Assert.Equal("git", CommandActivityProgram.FromCommand("script -q -a /dev/null git status"));
        var inputs = new[] { "pwsh -NoProfile -Command -", "powershell -c -", "powershell.exe -File -" };
        foreach (var source in inputs) Assert.Equal(source, ShellCommandDisplay.ForWorkLog(source));
        output.WriteLine("native PowerShell stdin preflight: ordinary shell programs and prior literal wrapper label remain exact; expanded stdin strings unchanged");
        var actual = inputs.Select(CommandActivityProgram.FromCommand).ToArray();
        if (actual.SequenceEqual(new[] { "pwsh", "powershell", "powershell.exe" }))
            output.WriteLine("native PowerShell stdin old outcome: all three frozen standalone stdin markers still advertise a shell program label");
        Assert.True(actual.All(program => program is null),
            "native PowerShell stdin red: all three frozen standalone stdin markers must have no program label");
        output.WriteLine("native PowerShell stdin accepted: all three frozen stdin-only launches return no program label without reading or executing anything");
    }
}
