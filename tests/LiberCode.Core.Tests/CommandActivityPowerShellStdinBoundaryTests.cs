using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CommandActivityPowerShellStdinBoundaryTests
{
    [Theory]
    [InlineData("pwsh -c -")]
    [InlineData("pwsh.exe -File -")]
    [InlineData("powershell -Command -")]
    [InlineData("powershell.exe -NoProfile -Command -")]
    [InlineData("PWSH.EXE -NOPROFILE -COMMAND -")]
    [InlineData("powershell\t-NoProfile\t-c\t-\t")]
    [InlineData("pwsh -NoProfile -File -")]
    [InlineData("bash -c 'pwsh -c -'")]
    public void ExplicitLiteralStdinMarkersUseTheGenericActivityLabel(string source)
    {
        Assert.Null(CommandActivityProgram.FromCommand(source));
        Assert.Equal(source, ShellCommandDisplay.ForWorkLog(source));
    }

    [Theory]
    [InlineData("pwsh", "pwsh")]
    [InlineData("pwsh -NoProfile", "pwsh")]
    [InlineData("powershell.exe -File build.ps1", "powershell.exe")]
    [InlineData("pwsh -Command \"Get-Date\"", "pwsh")]
    [InlineData("powershell -c - extra", "powershell")]
    [InlineData("pwsh -c", "pwsh")]
    [InlineData("pwsh -c --", "pwsh")]
    [InlineData("pwsh -c \"-\"", "pwsh")]
    [InlineData("pwsh -c '-'", "pwsh")]
    [InlineData("pwsh \"-c\" -", "pwsh")]
    [InlineData("pwsh -NonInteractive -Command -", "pwsh")]
    [InlineData("pwsh -NoProfile -NoProfile -c -", "pwsh")]
    [InlineData("pwsh -NoProfile -", "pwsh")]
    [InlineData("pwsh -EncodedCommand -", "pwsh")]
    [InlineData("pwsh -c\n-", "pwsh")]
    [InlineData("pwsh -c -\nother", "pwsh")]
    [InlineData("pwsh -c - | other", "pwsh")]
    [InlineData("pwsh -c - > output", "pwsh")]
    [InlineData("\"pwsh\" -c -", "pwsh")]
    [InlineData("p\"wsh\" -c -", "pwsh")]
    [InlineData("C:\\PowerShell\\pwsh.exe -c -", "pwsh.exe")]
    [InlineData("/usr/bin/pwsh -c -", "pwsh")]
    [InlineData("ordinary -Command -", "ordinary")]
    [InlineData("pwshx -Command -", "pwshx")]
    public void OrdinaryOrAmbiguousLaunchesRetainExistingShellName(string source, string expected) =>
        Assert.Equal(expected, CommandActivityProgram.FromCommand(source));
}
