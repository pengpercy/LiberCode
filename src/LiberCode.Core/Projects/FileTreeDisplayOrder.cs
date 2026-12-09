using System.Globalization;

namespace LiberCode.Core.Projects;

/// <summary>Ordering for file tree captions only; it neither resolves nor opens a name.</summary>
public static class FileTreeDisplayOrder
{
    public static int Compare(string left, bool leftIsDirectory, string right, bool rightIsDirectory)
    {
        if (leftIsDirectory != rightIsDirectory) return leftIsDirectory ? -1 : 1;
        var order = CultureInfo.CurrentCulture.CompareInfo.Compare(left, right,
            CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.NumericOrdering);
        return order != 0 ? order : StringComparer.Ordinal.Compare(left, right);
    }
}
