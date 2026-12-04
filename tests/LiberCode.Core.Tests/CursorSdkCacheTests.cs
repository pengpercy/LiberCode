using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CursorSdkCacheTests
{
    [Theory]
    [InlineData("marker-missing")]
    [InlineData("marker-empty")]
    [InlineData("marker-old-pin")]
    [InlineData("marker-oversized")]
    [InlineData("manifest-missing")]
    [InlineData("manifest-truncated")]
    [InlineData("manifest-not-object")]
    [InlineData("manifest-oversized")]
    [InlineData("manifest-invalid-encoding")]
    [InlineData("package-wrong-name")]
    [InlineData("package-wrong-pin")]
    public void CursorSdkCacheRejectsCorruptionAndRecognizesRestoredPinnedFiles(string fault)
    {
        var data = Directory.CreateTempSubdirectory("libercode-cursor-cache-");
        try
        {
            var pin = ProviderSetup.CursorSdkVersion;
            var root = Path.Combine(data.FullName, "cursor-sdk", pin);
            var marker = Path.Combine(root, "ready");
            var manifest = Path.Combine(root, "node_modules", "@cursor", "sdk", "package.json");
            Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
            File.WriteAllText(Path.Combine(root, "cursor-sdk.mjs"), "// inert fixture");
            string Package(string name, string version) => $$"""{"name":"{{name}}","version":"{{version}}"}""";
            void Restore()
            {
                File.WriteAllText(marker, pin);
                // Legal trailing JSON whitespace exercises the inclusive byte cap.
                File.WriteAllText(manifest, Package("@cursor/sdk", pin).PadRight(ProviderSetup.CursorSdkMaxManifestBytes));
            }

            Restore();
            var setup = new ProviderSetup(data.FullName);
            Assert.True(setup.HasPinnedCursorSdkFiles());
            switch (fault)
            {
                case "marker-missing": File.Delete(marker); break;
                case "marker-empty": File.WriteAllText(marker, ""); break;
                case "marker-old-pin": File.WriteAllText(marker, "0.0.0"); break;
                case "marker-oversized": File.WriteAllText(marker, pin.PadRight(ProviderSetup.CursorSdkMaxManifestBytes + 1)); break;
                case "manifest-missing": File.Delete(manifest); break;
                case "manifest-truncated": File.WriteAllText(manifest, "{"); break;
                case "manifest-not-object": File.WriteAllText(manifest, "[]"); break;
                case "manifest-oversized":
                    File.WriteAllText(manifest, Package("@cursor/sdk", pin).PadRight(ProviderSetup.CursorSdkMaxManifestBytes + 1));
                    break;
                case "manifest-invalid-encoding": File.WriteAllBytes(manifest, [0xff, 0xfe, 0x7b]); break;
                case "package-wrong-name": File.WriteAllText(manifest, Package("other", pin)); break;
                case "package-wrong-pin": File.WriteAllText(manifest, Package("@cursor/sdk", "0.0.0")); break;
            }
            Assert.False(setup.HasPinnedCursorSdkFiles());
            Assert.False(setup.HasCursorSdk);
            Restore();
            Assert.True(setup.HasPinnedCursorSdkFiles());
        }
        finally { data.Delete(recursive: true); }
    }
}
