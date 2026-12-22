using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Providers;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeApprovalVisibleControls()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string named = "echo one\rtwo\r\nthree\u001B[2K\b \u202Eruof\u202C\u2028five\u200B";
        const string expected = "echo one⟦\\r⟧two⟦\\r⟧\nthree⟦\\e⟧[2K⟦\\b⟧ ⟦U+202E⟧ruof⟦U+202C⟧⟦U+2028⟧five⟦U+200B⟧";
        using var lifetime = new CancellationTokenSource();
        var window = new Window { Width = 820, Height = 530 };
        try
        {
            window.Show();
            window.Activate();
            var visible = Mount(named, out var request, out var model);
            Console.WriteLine("native approval visible-controls preflight: exact unsettled inert provider request and real mounted selectable approval detail");
            if (visible.Text == named)
                Console.WriteLine("native approval visible-controls old outcome: hidden control characters are bound as raw invisible text");
            Require(visible.Text == expected,
                "native approval visible-controls red: the real approval detail must name hidden controls without changing drawn text");
            Require(request.Action == named && model.Action == named && !model.DecisionSubmitted,
                "the original provider request and raw action remain unmodified and unsettled");

            const string ordinary = "git commit -m 'café é 漢字 نمی 👩‍💻 👩🏽‍💻 🏳️‍🌈 2️⃣ C:\\repo \\r U+202E'\n\tgit push";
            visible = Mount(ordinary, out request, out model);
            Require(visible.Text == ordinary && request.Action == ordinary && model.Action == ordinary && !model.DecisionSubmitted,
                "ordinary combining text, emoji, line feed and tab preserve exact original content");

            const string spoof = "literal \\r U+202E ⟦\\r⟧ ⟦U+202E⟧ vs \r \u202E ⟦\r⟧";
            const string unambiguous = "literal \\r U+202E ⟦⟦\\r⟧⟧ ⟦⟦U+202E⟧⟧ vs ⟦\\r⟧ ⟦U+202E⟧ ⟦⟦⟦\\r⟧⟧⟧";
            visible = Mount(spoof, out request, out model);
            Require(visible.Text == unambiguous && request.Action == spoof && !model.DecisionSubmitted &&
                window.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                    (text.Text is "Hidden characters are named inside ⟦ ⟧. Literal ⟦ or ⟧ characters are doubled." or
                        "不可见字符的名称置于 ⟦ ⟧ 中；原文中的 ⟦ 或 ⟧ 会重复显示。")),
                "the real card distinguishes literal spellings and literal delimiters from actual named controls and explains the escaping");

            const string categories = "a\b\u0000\u007F\u0085\u2029\u2067\u200Dg\U000E0072";
            visible = Mount(categories, out request, out model);
            Require(visible.Text == "a⟦\\b⟧⟦U+0000⟧⟦U+007F⟧⟦U+0085⟧⟦U+2029⟧⟦U+2067⟧⟦U+200D⟧g⟦U+E0072⟧" &&
                request.Action == categories && !model.DecisionSubmitted,
                "the actual card names C0/C1, separators, bidi controls and standalone ignorable characters");

            visible = Mount("\r", out request, out model);
            Require(visible.Text == "⟦\\r⟧" && request.Action == "\r" && !model.DecisionSubmitted,
                "a whitespace-only hidden provider action cannot be mistaken for missing detail");

            Console.WriteLine("native approval visible-controls accepted: hidden controls delimited, literal spellings distinct, ordinary text intact, raw request unchanged, no decision made");

            SelectableTextBlock Mount(string raw, out ProviderApproval original, out PendingPreviewAction pending)
            {
                var request = (ProviderApproval)Activator.CreateInstance(typeof(ProviderApproval), hidden, null,
                    ["Codex · Shell", raw, lifetime.Token, TimeSpan.FromMinutes(2)], null)!;
                var model = new PendingPreviewAction(true);
                typeof(PendingPreviewAction).GetProperty("Approval", hidden)!.SetValue(model, request);
                var card = new ApprovalCard { DataContext = model };
                window.Content = card;
                WaitFor(() => card.IsEffectivelyVisible && card.GetVisualDescendants().OfType<SelectableTextBlock>()
                    .Any(text => text.IsEffectivelyVisible && text.Bounds.Width > 0) &&
                    card.GetVisualDescendants().OfType<TextBlock>()
                        .Any(text => text.IsEffectivelyVisible && text.Text == "Codex · Shell"),
                    "the real card mounts the exact provider approval prompt and detail");
                var buttons = card.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("approval-action")).ToArray();
                Require(buttons.Length == 2 && buttons.All(button => button.IsEffectivelyEnabled &&
                        ReferenceEquals(button.Command, model.DecideCommand)) &&
                    buttons.Select(button => button.CommandParameter).ToHashSet().SetEquals(["allow", "deny"]) &&
                    !model.DecisionSubmitted && request.Action == raw,
                    "both existing typed decisions remain available on this request; no decision is invoked");
                original = request;
                pending = model;
                return card.GetVisualDescendants().OfType<SelectableTextBlock>().Single(text => text.IsEffectivelyVisible);
            }
        }
        finally { window.Close(); }
    }
}
