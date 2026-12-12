namespace LiberCode.Core.Projects;

/// <summary>URL projection only; the initiating desktop action owns SSH and filesystem admission.</summary>
public static class RemoteFileEditorLocation
{
    public static string? Build(string editor, string sshTarget, string absolutePath, bool? isFile)
    {
        if (!SafeSshTarget(sshTarget) || !absolutePath.StartsWith('/') ||
            !TryRelativePath(absolutePath[1..], out var parts)) return null;
        var location = "/" + string.Join("/", parts.Select(Uri.EscapeDataString));
        var position = isFile == true ? ":1:1" : "?windowId=_blank";
        var encodedHost = Uri.EscapeDataString(sshTarget);
        return editor switch
        {
            "VS Code" => $"vscode://vscode-remote/ssh-remote+{encodedHost}{location}{position}",
            "Cursor" => $"cursor://vscode-remote/ssh-remote+{encodedHost}{location}{position}",
            "Zed" => $"zed://ssh/{sshTarget}{location}",
            "PyCharm" => Gateway(sshTarget, absolutePath, "PY"),
            "IntelliJ IDEA" => Gateway(sshTarget, absolutePath, "IU"),
            _ => null
        };
    }

    public static bool TryRelativePath(string path, out string[] parts)
    {
        parts = [];
        if (path.Length is 0 or > 2048 || path.IndexOfAny(['\\', ':']) >= 0 || path.Any(char.IsControl)) return false;
        var segments = path.Split('/');
        if (segments.Any(part => part is "" or "." or "..")) return false;
        parts = segments;
        return true;
    }

    private static bool SafeSshTarget(string host)
    {
        var parts = host.Split('@');
        return parts.Length is 1 or 2 && parts.All(part => part.Length is > 0 and <= 253 &&
            (char.IsAsciiLetterOrDigit(part[0]) || part[0] is '_') &&
            part.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'));
    }

    private static string Gateway(string target, string path, string editor)
    {
        var at = target.IndexOf('@');
        var alias = at < 0 ? target : target[(at + 1)..];
        var login = at < 0 ? "" : "&u=" + Uri.EscapeDataString(target[..at]);
        var project = Uri.EscapeDataString(path).Replace("%20", "+", StringComparison.Ordinal);
        return $"jetbrains://gateway/ssh/environment?h={Uri.EscapeDataString(alias)}&launchIde=true&ideHint={editor}&projectHint={project}{login}";
    }
}
