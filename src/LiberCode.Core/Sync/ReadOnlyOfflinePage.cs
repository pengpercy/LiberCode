using System.Text.Encodings.Web;

namespace LiberCode.Core.Sync;

/// <summary>Static, portable plain-text presentation of a single expressly approved excerpt.</summary>
public static class ReadOnlyOfflinePage
{
    public const int MaximumExcerptLength = 8_000;

    /// <summary>Accepts no URLs, attachment objects, account identity, scope labels or transport secrets.</summary>
    public static string RenderApprovedExcerpt(string excerpt, bool english)
    {
        if (string.IsNullOrWhiteSpace(excerpt) || excerpt.Length > MaximumExcerptLength || excerpt.Contains('\0'))
            throw new ArgumentException("An approved excerpt within the export limit is required.", nameof(excerpt));

        var projection = ReadOnlyProjection.FromSnapshot("offline-excerpt", 0,
            [new ReadOnlyProjectionRow("excerpt", excerpt)]);
        var title = english ? "LiberCode offline snapshot" : "LiberCode 离线快照";
        var detail = english ? "Read-only copy" : "只读副本";
        var notice = english
            ? "This file contains only the approved excerpt. It is not a live connection. Revoking access in LiberCode does not remove copies of this file."
            : "此文件只包含批准导出的正文，不会连接 LiberCode。撤销共享不会删除已经保存或转发的副本。";
        return $$"""
            <!doctype html>
            <html lang="{{(english ? "en" : "zh-Hans")}}">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="color-scheme" content="light dark">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
            <title>{{HtmlEncoder.Default.Encode(title)}}</title>
            <style>
            :root { color-scheme: light dark; font-family: system-ui, sans-serif; }
            body { margin: 0; background: Canvas; color: CanvasText; line-height: 1.55; }
            main { box-sizing: border-box; margin-inline: auto; width: min(100%, 48rem); padding: clamp(1rem, 5vw, 3rem); }
            h1 { margin: .2rem 0 .8rem; font-size: clamp(1.45rem, 5vw, 2rem); line-height: 1.22; }
            p { margin-block: .5rem 1rem; }
            .label { font-weight: 650; margin-bottom: .5rem; }
            .excerpt { padding: 1rem; border: 1px solid GrayText; border-radius: .6rem; white-space: pre-wrap; overflow-wrap: anywhere; unicode-bidi: plaintext; }
            </style>
            </head>
            <body>
            <main>
            <header><p class="label">{{HtmlEncoder.Default.Encode(detail)}}</p><h1>{{HtmlEncoder.Default.Encode(title)}}</h1><p>{{HtmlEncoder.Default.Encode(notice)}}</p></header>
            <article class="excerpt" dir="auto">{{HtmlEncoder.Default.Encode(projection.Rows["excerpt"])}}</article>
            </main>
            </body>
            </html>
            """;
    }
}
