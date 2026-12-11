using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class RemoteFileEditorLocationTests
{
    [Theory]
    [InlineData("VS Code", true, "vscode://vscode-remote/ssh-remote+sol/tmp/my%20file.md:1:1")]
    [InlineData("Cursor", true, "cursor://vscode-remote/ssh-remote+sol/tmp/my%20file.md:1:1")]
    [InlineData("VS Code", false, "vscode://vscode-remote/ssh-remote+sol/tmp/my%20file.md?windowId=_blank")]
    [InlineData("VS Code", null, "vscode://vscode-remote/ssh-remote+sol/tmp/my%20file.md?windowId=_blank")]
    [InlineData("Zed", true, "zed://ssh/sol/tmp/my%20file.md")]
    [InlineData("PyCharm", true, "jetbrains://gateway/ssh/environment?h=sol&launchIde=true&ideHint=PY&projectHint=%2Ftmp%2Fmy+file.md")]
    public void AddsTheLocationOnlyForConfirmedFileTargetsInVscodeFamily(string editor, bool? file, string expected) =>
        Assert.Equal(expected, RemoteFileEditorLocation.Build(editor, "sol", "/tmp/my file.md", file));

    [Theory]
    [InlineData("https://unsupported.example", "/tmp/file")]
    [InlineData("sol", "file")]
    [InlineData("sol", "/tmp/../file")]
    [InlineData("sol", "//tmp/file")]
    [InlineData("sol", "/tmp\\file")]
    public void RejectsForeignDestinationSyntax(string host, string path) =>
        Assert.Null(RemoteFileEditorLocation.Build("VS Code", host, path, true));
}
