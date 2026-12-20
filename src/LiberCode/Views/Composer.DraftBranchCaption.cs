using Avalonia.Data.Converters;

namespace LiberCode.Views;

public partial class Composer
{
    public static FuncMultiValueConverter<object, string> DraftBranchCaptionConverter { get; } = new(values =>
    {
        var fields = values.ToArray();
        // The side card keeps using DetailsBranchDisplay (the actual checkout).
        // Only this named draft footer prefers a verified, explicit worktree base.
        return fields is [true, string { Length: > 0 }, string { Length: > 0 } drafted, _]
            ? drafted : fields.ElementAtOrDefault(3) as string ?? "";
    });
}
