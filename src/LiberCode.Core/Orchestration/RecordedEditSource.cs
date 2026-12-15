using LiberCode.Contracts;
using LiberCode.Core.Preview;

namespace LiberCode.Core.Orchestration;

// A provider path can label the comparison, but only an independently attached
// reference to this exact workspace file can be used to navigate from it.
public sealed class RecordedEditSource
{
    private RecordedEditSource(string root, string path)
    {
        Root = root;
        _path = path;
        Label = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
    }

    private readonly string _path;
    public string Root { get; }
    public string Label { get; }

    public static RecordedEditSource? FromActivity(string root, string name)
    {
        if (name.Length is 0 or > TimelineToolOutput.MaximumPathCharacters ||
            name.Any(c => char.IsControl(c) || c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069') ||
            name.Split('/', '\\').Any(part => part is "." or "..") ||
            WorkspaceFilePreviewRoute.Resolve(name, root, [root]) is not
                { Kind: WorkspaceFilePreviewKind.File, Path: { } path }) return null;
        var source = new RecordedEditSource(root, path);
        // Reject aliases, including drive-relative paths and ambiguous separators.
        if (name == path) return source;
        return name == source.Label && !name.Contains('\\') && !name.Contains(':') ? source : null;
    }

    public InlineFileReference? Match(IReadOnlyList<InlineFileReference> references)
    {
        InlineFileReference? result = null;
        foreach (var reference in references)
        {
            if (reference.FullPath != _path) continue;
            if (result is not null || reference.FileName != Path.GetFileName(_path)) return null;
            result = reference;
        }
        return result;
    }
}
