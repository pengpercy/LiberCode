using LiberCode.Core.Projects;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal sealed record FileViewportKey(string? Thread, string Project, string Checkout, string File);
    private sealed class FileViewportKeyComparer : IEqualityComparer<FileViewportKey>
    {
        public bool Equals(FileViewportKey? left, FileViewportKey? right) => left is not null && right is not null &&
            left.Thread == right.Thread && left.Project == right.Project &&
            ProjectWorkspace.PathComparer.Equals(left.Checkout, right.Checkout) &&
            ProjectWorkspace.PathComparer.Equals(left.File, right.File);

        public int GetHashCode(FileViewportKey key) => HashCode.Combine(key.Thread, key.Project,
            ProjectWorkspace.PathComparer.GetHashCode(key.Checkout), ProjectWorkspace.PathComparer.GetHashCode(key.File));
    }

    private static readonly FileViewportKeyComparer FileViewportKeys = new();
    internal static bool SameSourceViewport(FileViewportKey? left, FileViewportKey right) => FileViewportKeys.Equals(left, right);
    private readonly Dictionary<FileViewportKey, double> _sourceViewportOffsets = new(FileViewportKeys);

    internal double GetSourceViewport(FileViewportKey key) => _sourceViewportOffsets.GetValueOrDefault(key);

    internal void SetSourceViewport(FileViewportKey key, double offset)
    {
        if (!double.IsFinite(offset) || offset < 0) return;
        if (!_sourceViewportOffsets.ContainsKey(key) && _sourceViewportOffsets.Count >= 128)
            _sourceViewportOffsets.Remove(_sourceViewportOffsets.Keys.First());
        _sourceViewportOffsets[key] = offset;
    }
}
