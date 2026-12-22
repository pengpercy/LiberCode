using System.Data.Common;
using System.Text.Json;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal const string DetailsSectionOrderSetting = "threadDetails.sectionOrder.v1";
    private static readonly string[] DefaultDetailsSections = ["workspace", "diagnostics", "git", "relationships"];
    private string[] _detailsSectionOrder = DefaultDetailsSections;
    internal IReadOnlyList<string> DetailsSectionOrder => _detailsSectionOrder;
    internal sealed record DetailsSectionOrderReceipt(string? Raw, string[] Order);

    internal DetailsSectionOrderReceipt? ReadDetailsSectionOrder()
    {
        if (IsOrchestrationClosing || PersistentEngine is not { } store) return null;
        try
        {
            var raw = store.ReadSetting(DetailsSectionOrderSetting);
            if (ParseDetailsSectionOrder(raw) is not { } order) return null;
            AcceptDetailsSectionOrder(order);
            return new(raw, order);
        }
        catch (DbException) { return null; }
    }

    internal bool TryChangeDetailsSectionOrder(DetailsSectionOrderReceipt receipt, string action)
    {
        return CommitDetailsSectionOrder(receipt, DetailsSectionOrderAfter(receipt, action));
    }

    internal bool TryMoveDetailsSectionOrder(DetailsSectionOrderReceipt receipt, string source, string target)
    {
        if (source == target || !DefaultDetailsSections.Contains(source) || !DefaultDetailsSections.Contains(target))
            return false;
        var from = Array.IndexOf(receipt.Order, source);
        var to = Array.IndexOf(receipt.Order, target);
        if (from < 0 || to < 0) return false;
        var next = receipt.Order.ToList();
        next.RemoveAt(from);
        next.Insert(to, source);
        return CommitDetailsSectionOrder(receipt, next.ToArray());
    }

    private bool CommitDetailsSectionOrder(DetailsSectionOrderReceipt receipt, string[]? next)
    {
        if (!CanConfigureRecordedThreadDetails || PersistentEngine is not { } store || next is null) return false;
        var order = next.SequenceEqual(DefaultDetailsSections) ? "" : string.Join(",", next.Select(id => '"' + id + '"'));
        var encoded = $$"""{"revision":"{{Guid.NewGuid():N}}","order":[{{order}}]}""";
        try
        {
            if (!store.TryTransformSetting(DetailsSectionOrderSetting,
                    raw => raw == receipt.Raw ? encoded : null, timeoutSeconds: 1)) return false;
            AcceptDetailsSectionOrder(next);
            return true;
        }
        catch (DbException) { return false; }
    }

    internal static string[]? DetailsSectionOrderAfter(DetailsSectionOrderReceipt receipt, string action)
    {
        if (action == "reset") return receipt.Order.SequenceEqual(DefaultDetailsSections) ? null : DefaultDetailsSections;
        var split = action.IndexOf(':');
        if (split <= 0) return null;
        var direction = action[(split + 1)..] switch { "up" => -1, "down" => 1, _ => 0 };
        var index = Array.IndexOf(receipt.Order, action[..split]);
        var target = index + direction;
        if (index < 0 || direction == 0 || (uint)target >= (uint)receipt.Order.Length) return null;
        var next = receipt.Order.ToArray();
        (next[index], next[target]) = (next[target], next[index]);
        return next;
    }

    private void AcceptDetailsSectionOrder(string[] order)
    {
        if (_detailsSectionOrder.SequenceEqual(order)) return;
        _detailsSectionOrder = order;
        OnPropertyChanged(nameof(DetailsSectionOrder));
    }

    private static string[]? ParseDetailsSectionOrder(string? raw)
    {
        if (raw is null or "") return DefaultDetailsSections;
        if (raw.Length > 512) return null;
        try
        {
            using var json = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 2 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("revision", out var revision) || revision.ValueKind != JsonValueKind.String ||
                !Guid.TryParseExact(revision.GetString(), "N", out _) ||
                !root.TryGetProperty("order", out var entries) || entries.ValueKind != JsonValueKind.Array ||
                entries.GetArrayLength() > 16) return null;
            var order = new List<string>(DefaultDetailsSections.Length);
            foreach (var item in entries.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } id &&
                    DefaultDetailsSections.Contains(id) && !order.Contains(id)) order.Add(id);
            // Keep the saved relative order; a new section follows its default predecessor.
            for (var index = 0; index < DefaultDetailsSections.Length; index++)
            {
                var id = DefaultDetailsSections[index];
                if (order.Contains(id)) continue;
                order.Insert(index == 0 ? 0 : order.IndexOf(DefaultDetailsSections[index - 1]) + 1, id);
            }
            return order.ToArray();
        }
        catch (JsonException) { return null; }
    }
}
