using LiberCode.Core.Updates;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3StableUpdateNotesIdentityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheStableCandidateRetainsItsOwnExistingNotesInEitherListingOrder(bool reverseOrder)
    {
        const string shown = "**v9.2.0** · 2 changes from 1 contributors\r\n" +
            "## Highlights\r\n- Stable highlights\r\n## Fixes\r\n- Stable fixes";
        var stableBody = shown + "\r\n\r\n<details>\r\n<summary>Full changelog</summary>\r\n- raw only\r\n</details>";
        GitHubReleaseDto[] releases =
        [
            Release("v9.7.0-nightly.20261112.4606", "Wrong nightly notes", prerelease: true),
            Release("v9.5.0", "Wrong draft notes", draft: true),
            Release("v9.1.0", "Wrong other stable notes"),
            Release("v9.6.0-nightly.20261112.4609", "Wrong malformed stable-tag notes"),
            Release("v9.2.0", stableBody)
        ];
        if (reverseOrder) Array.Reverse(releases);

        var selected = UpdateService.SelectBestUpdate(releases, new Version(9, 0, 0));

        Assert.NotNull(selected);
        Assert.Equal("v9.2.0", selected.TagName);
        Assert.Equal(stableBody, selected.ReleaseNotes);
        Assert.Equal(shown, ReleaseNotesPresentation.VisibleMarkdown(selected.ReleaseNotes));
        Assert.Null(selected.MatchedAsset);
    }

    private static GitHubReleaseDto Release(string tag, string notes, bool draft = false, bool prerelease = false) =>
        new(tag, null, notes, "", draft, prerelease, []);
}
