using System.Text;
using System.Xml.Linq;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Pure captured-byte contract of the native local favicon adaptation.
    // Never opens a path or invokes the renderer on these refusal vectors.
    internal static void NativeProjectFaviconRootColor15Direct()
    {
        const string style = ":root{color:#111827}@media(prefers-color-scheme:dark){:root{color:#F8FAFC}}";
        const string path = "M 40 220 L 220 40 L 400 220 L 220 400 Z";
        const string frozen =
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 440 440\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"9\"><style>" +
            style + "</style><path d=\"" + path + "\"/></svg>";
        const string ns = "http://www.w3.org/2000/svg";

        Admit(frozen, "#111827", "#F8FAFC");
        Admit(frozen.Replace("#111827", "#aBcDeF", StringComparison.Ordinal)
            .Replace("#F8FAFC", "#0b1C2d", StringComparison.Ordinal), "#aBcDeF", "#0b1C2d");
        Admit(frozen.Replace("#F8FAFC", "#111827", StringComparison.Ordinal), "#111827", "#111827");

        var rejected = new (string Name, string Source)[]
        {
            ("empty", ""),
            ("ordinary literal no CSS", frozen.Replace("<style>" + style + "</style>", "", StringComparison.Ordinal)
                .Replace("currentColor", "#111827", StringComparison.Ordinal)),
            ("missing root stroke", Swap(" stroke=\"currentColor\"", "")),
            ("other root stroke", Swap("currentColor", "#111827")),
            ("other root fill", Swap("fill=\"none\"", "fill=\"currentColor\"")),
            ("missing root namespace", Swap(" xmlns=\"" + ns + "\"", "")),
            ("foreign default namespace", Swap(ns, "urn:fixture:foreign")),
            ("duplicate stroke", Swap("stroke=\"currentColor\"", "stroke=\"currentColor\" stroke=\"#111827\"")),
            ("unknown root data", Swap("stroke-width=\"9\"", "stroke-width=\"9\" data-hidden=\"literal\"")),
            ("root style attribute", Swap("stroke-width=\"9\"", "stroke-width=\"9\" style=\"color:#111827\"")),
            ("foreign namespace attribute", Swap("stroke-width=\"9\"", "stroke-width=\"9\" xmlns:f=\"urn:fixture\" f:flag=\"x\"")),
            ("root event attribute", Swap("stroke-width=\"9\"", "stroke-width=\"9\" onload=\"fixture\"")),
            ("missing CSS", Swap("<style>" + style + "</style>", "")),
            ("duplicate CSS", Swap("</style>", "</style><style>" + style + "</style>")),
            ("CSS attribute", Swap("<style>", "<style type=\"text/css\">")),
            ("CSS empty", Swap(style, "")),
            ("CSS wrong mode", Swap("scheme:dark", "scheme:light")),
            ("CSS media extra", Swap("</style>", "@media(prefers-color-scheme:light){:root{color:#FFFFFF}}</style>")),
            ("CSS extra selector", Swap("</style>", ".a{fill:#FFFFFF}</style>")),
            ("CSS extra statement", Swap("#111827}", "#111827;opacity:0}")),
            ("CSS URL", Swap("#111827", "url(#fixture)")),
            ("CSS import", Swap("<style>", "<style>@import 'fixture';")),
            ("CSS escape", Swap("#111827", "#11182\\37")),
            ("CSS short hex", Swap("#111827", "#123")),
            ("CSS invalid hex", Swap("#F8FAFC", "#F8FAGC")),
            ("CSS alpha hex", Swap("#111827", "#111827FF")),
            ("CSS whitespace", Swap(":root{", ":root {")),
            ("CSS unexpected case", Swap(":root{", ":ROOT{")),
            ("CSS entity spelling", Swap(":root{", ":r&#111;ot{")),
            ("CSS CDATA", Swap("<style>" + style + "</style>", "<style><![CDATA[" + style + "]]></style>")),
            ("CSS nested element", Swap("</style>", "<span/></style>")),
            ("XML comment", Swap("<style>", "<!--fixture--><style>")),
            ("XML declaration", "<?xml version=\"1.0\"?>" + frozen),
            ("XML processing instruction", "<?fixture x?>" + frozen),
            ("XML doctype", "<!DOCTYPE svg>" + frozen),
            ("XML entity", "<!DOCTYPE svg [<!ENTITY p 'fixture'>]>" + frozen),
            ("XML unclosed", Swap("</svg>", "")),
            ("XML trailing second root", frozen + "<svg xmlns=\"" + ns + "\"/>"),
            ("foreign child", Swap("<path ", "<f:path xmlns:f=\"urn:fixture\" ")),
            ("script child", Swap("</svg>", "<script>fixture</script></svg>")),
            ("image child", Swap("</svg>", "<image href=\"fixture.png\"/></svg>")),
            ("additional path", Swap("</svg>", "<path d=\"M 0 0 L 1 1\"/></svg>")),
            ("nested group", Swap("<path d=\"" + path + "\"/>", "<g><path d=\"" + path + "\"/></g>")),
            ("path href", Swap("<path ", "<path href=\"fixture.svg\" ")),
            ("path paint override", Swap("<path ", "<path stroke=\"currentColor\" ")),
            ("path missing geometry", Swap(" d=\"" + path + "\"", "")),
            ("path text", Swap(" Z\"/>", " Z\">fixture</path>")),
            ("missing viewBox", Swap(" viewBox=\"0 0 440 440\"", "")),
            ("zero viewport", Swap("0 0 440 440", "0 0 0 440")),
            ("out of bounds viewport", Swap("0 0 440 440", "0 0 32769 440")),
            ("negative stroke width", Swap("stroke-width=\"9\"", "stroke-width=\"-9\"")),
            ("nonfinite stroke width", Swap("stroke-width=\"9\"", "stroke-width=\"1e9999\"")),
            ("invalid path token", Swap(path, "M 0 0 Q invalid")),
            ("nonfinite path coordinate", Swap(path, "M 0 0 L 1e9999 1")),
            ("out of bounds path", Swap(path, "M 0 0 L 32769 1")),
            ("unsupported paint URL", Swap("fill=\"none\"", "fill=\"url(#fixture)\"")),
            ("Unicode input", Swap(":root", ":röö t")),
            ("control input", Swap("<style>", "<style>\t")),
            ("oversized literal", frozen + new string(' ', 65_537 - frozen.Length))
        };
        foreach (var (name, value) in rejected)
            Refuse(Encoding.UTF8.GetBytes(value), name);
        Refuse([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(frozen)], "UTF-8 BOM");
        Refuse([0xFF, 0xFE, 0xFD], "invalid UTF-8");
        Refuse([0], "NUL");
        Require(rejected.Length + 3 == 62, "exact direct refusal count");
        Console.WriteLine("Native project favicon root color 15 direct accepted: exact frozen, mixed-case and same-color pairs; both variants pass existing passive SVG validation; sixty-two strict grammar and geometry refusals without output.");

        string Swap(string from, string to) => frozen.Replace(from, to, StringComparison.Ordinal);

        void Admit(string input, string expectedLight, string expectedDark)
        {
            var raw = Encoding.UTF8.GetBytes(input);
            var before = raw.ToArray();
            Require(ProjectFaviconRootColorVariants.TryPrepare(raw, out var light, out var dark),
                "bounded exact native root color grammar must yield both literal variants");
            Require(raw.SequenceEqual(before) && !ReferenceEquals(raw, light) && !ReferenceEquals(raw, dark),
                "exact captured source bytes remain untouched by passive variant preparation");
            CheckVariant(light, expectedLight);
            CheckVariant(dark, expectedDark);
        }

        void CheckVariant(byte[] bytes, string expected)
        {
            Require(StaticSvgAttachmentPreview.ValidateCapturedWorkspaceBytes(bytes) is not null,
                "each prepared literal variant independently passes existing bounded passive workspace SVG validation");
            var text = Encoding.UTF8.GetString(bytes);
            Require(!text.Contains("currentColor", StringComparison.Ordinal) &&
                !text.Contains("<style", StringComparison.Ordinal) && !text.Contains("@media", StringComparison.Ordinal),
                "literal variant never forwards captured CSS or indirect paint");
            var root = XDocument.Parse(text).Root;
            Require(root is not null && root.Name == XName.Get("svg", ns) &&
                root.Attribute("viewBox")?.Value == "0 0 440 440" &&
                root.Attribute("fill")?.Value == "none" &&
                string.Equals(root.Attribute("stroke")?.Value, expected, StringComparison.OrdinalIgnoreCase) &&
                root.Attribute("stroke-width")?.Value == "9" &&
                root.Elements().Count() == 1 &&
                root.Elements().Single().Name == XName.Get("path", ns) &&
                root.Elements().Single().Attribute("d")?.Value == path,
                "literal variant keeps the exact admitted frozen root/path geometry and scheme-specific stroke");
        }

        static void Refuse(byte[] bytes, string description)
        {
            var original = bytes.ToArray();
            Require(!ProjectFaviconRootColorVariants.TryPrepare(bytes, out var light, out var dark) &&
                light.Length == 0 && dark.Length == 0 && bytes.SequenceEqual(original),
                "refused SVG leaves source unchanged and yields no variant: " + description);
        }
    }
}
