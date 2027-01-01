using LiberCode.Core.Persistence;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Synthetic local settings only. No provider, credentials or real database.
    internal static void NativeProviderModelVisibilityPeer563Direct()
    {
        const string instance = "codex_work";
        const string other = "claude_work";
        const string key = "composer.hiddenModels:codex_work";
        const string otherKey = "composer.hiddenModels:claude_work";
        const string orderKey = "composer.modelOrder:codex_work";
        const string otherOrderKey = "composer.modelOrder:claude_work";
        using var temp = new TempInspectorFindDirectory();
        var db = Path.Combine(temp.Root.FullName, "model-visibility.sqlite");
        using var a = new SqliteOrchestrationEngine(db);
        using var b = SqliteOrchestrationEngine.OpenCurrentSchema(db);
        a.WriteHiddenProviderModels(instance, ["astra"]);
        a.WriteModelOrder(instance, ["sol"]);
        a.WriteHiddenProviderModels(other, ["opus"]);
        a.WriteModelOrder(other, ["sonnet", "opus"]);
        a.WriteSetting("fixture.independent", "untouched");
        var otherHidden = a.ReadSetting(otherKey);
        var otherOrder = a.ReadSetting(otherOrderKey);
        var originalOrder = a.ReadSetting(orderKey);
        var stale = a.ReadHiddenProviderModels(instance);
        Require(stale.SequenceEqual(["astra"]), "original exact local hidden preference");
        Require(b.SetHiddenProviderModel(instance, "luna", false, true) is { Applied: true, CurrentIds: ["astra", "luna"] },
            "peer explicit Luna hide commits one exact target");
        Require(a.SetHiddenProviderModel(instance, "astra", stale.Contains("astra", StringComparer.Ordinal), false)
            is { Applied: true, CurrentIds: ["luna"] } && b.ReadHiddenProviderModels(instance).SequenceEqual(["luna"]),
            "stale unrelated explicit Show Astra preserves peer added Luna");
        Require(a.SetHiddenProviderModel(instance, "sol", false, true) is { Applied: true, CurrentIds: ["luna", "sol"] },
            "original second explicit hide adds Sol without losing Luna");
        var exact = a.ReadSetting(key);
        Require(b.SetHiddenProviderModel(instance, "sol", false, true) is { Applied: false, CurrentIds: ["luna", "sol"] } &&
            a.ReadSetting(key) == exact && b.ReadSetting(key) == exact,
            "stale already-desired target refuses a write and returns authoritative observation only");
        Require(a.SetHiddenProviderModel(instance, "sol", true, true) is { Applied: false, CurrentIds: ["luna", "sol"] } &&
            a.ReadSetting(key) == exact,
            "same desired bit is a no-op, no persistence rewrite");
        Require(b.SetHiddenProviderModel(instance, "sol", true, false) is { Applied: true, CurrentIds: ["luna"] } &&
            a.SetHiddenProviderModel(instance, "sol", true, false) is { Applied: false, CurrentIds: ["luna"] },
            "stale Show after peer Show remains visible, never inverted");
        Require(a.SetHiddenProviderModel(instance, "sol", false, true) is { Applied: true, CurrentIds: ["luna", "sol"] },
            "fresh explicit changed target bit is independently accepted");
        Require(a.ReadSetting(orderKey) == originalOrder && a.ReadSetting(otherKey) == otherHidden &&
            a.ReadSetting(otherOrderKey) == otherOrder && a.ReadSetting("fixture.independent") == "untouched",
            "hidden mutations never alter independent order, provider or arbitrary key");
        a.WriteModelOrder(instance, ["sol", "luna", "astra"]);
        using (var fresh = SqliteOrchestrationEngine.OpenCurrentSchema(db))
        {
            Require(fresh.ReadModelOrder(instance).SequenceEqual(["sol", "luna", "astra"]) &&
                fresh.ReadHiddenProviderModels(instance).SequenceEqual(["luna", "sol"]),
                "independent explicit order and committed hidden data survive reopening");
            fresh.WriteModelOrder(instance, []);
        }
        Require(b.ReadModelOrder(instance).Count == 0 && b.ReadHiddenProviderModels(instance).SequenceEqual(["luna", "sol"]) &&
            b.ReadSetting(otherKey) == otherHidden && b.ReadSetting(otherOrderKey) == otherOrder,
            "reset only order preserves exact frozen final hidden list and sibling provider");
        var committed = a.ReadSetting(key);
        foreach (var malformed in new[] { "{", "{}", "null", "[null]", "[1]", "[\"astra\",\"astra\"]",
            "[\" \"]", "[\"bad\\nname\"]", "[\"" + new string('x', 513) + "\"]", new string(' ', 262_145) })
        {
            b.WriteSetting(key, malformed);
            Require(a.SetHiddenProviderModel(instance, "astra", false, true) is { Applied: false, CurrentIds: null } &&
                b.ReadSetting(key) == malformed, "invalid legacy visibility serialization is never repaired or overwritten");
        }
        // SQLite UTF-8 byte cap, not just managed UTF-16 length. This
        // syntactically valid literal array stays under all per-ID/count
        // bounds and char cap, but exceeds the raw encoded byte cap.
        var wide = "[" + string.Join(',', Enumerable.Range(0, 300)
            .Select(i => "\"" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + new string('界', 400) + "\"")) + "]";
        Require(wide.Length < 262_144 && System.Text.Encoding.UTF8.GetByteCount(wide) > 262_144,
            "synthetic wide literal fixture differs in actual bytes and managed characters");
        b.WriteSetting(key, wide);
        Require(a.SetHiddenProviderModel(instance, "astra", false, true) is { Applied: false, CurrentIds: null } &&
            b.ReadSetting(key) == wide, "SQLite rejects oversized UTF-8 value before materializing the string");

        var many = Enumerable.Range(0, 2049).Select(i => "id" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        b.WriteHiddenProviderModels(instance, many);
        var manyRaw = b.ReadSetting(key);
        Require(a.SetHiddenProviderModel(instance, "astra", false, true) is { Applied: false, CurrentIds: null } &&
            a.ReadSetting(key) == manyRaw, "count overflow is not normalized or truncated");
        var full = many[..2048];
        b.WriteHiddenProviderModels(instance, full);
        var fullRaw = b.ReadSetting(key);
        Require(a.SetHiddenProviderModel(instance, "astra", false, true) is { Applied: false, CurrentIds.Count: 2048 } &&
            a.ReadSetting(key) == fullRaw, "exact full list refuses additional ID without deleting another member");
        Require(a.SetHiddenProviderModel(instance, "id0", true, false) is { Applied: true, CurrentIds.Count: 2047 } &&
            a.SetHiddenProviderModel(instance, "astra", false, true) is { Applied: true, CurrentIds.Count: 2048 } &&
            b.ReadHiddenProviderModels(instance).SequenceEqual(full.Skip(1).Append("astra")),
            "exact boundary deletion then append retains all untouched IDs and literal ordering");
        using (var raw = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db }.ToString()))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "UPDATE app_settings SET value=X'0102' WHERE key=$key;";
            cmd.Parameters.AddWithValue("$key", key);
            Require(cmd.ExecuteNonQuery() == 1, "synthetic invalid storage shape belongs only to fixture setting");
            Require(a.SetHiddenProviderModel(instance, "astra", false, true) is { Applied: false, CurrentIds: null },
                "nontext serialized value cannot be mistaken for absent preference");
            cmd.CommandText = "SELECT typeof(value)||':'||hex(value) FROM app_settings WHERE key=$key;";
            Require(cmd.ExecuteScalar() as string == "blob:0102", "invalid storage shape unchanged");
            // app_settings.value is NOT NULL in the current schema. Confirm a
            // direct NULL attempt cannot erase the exact fixture BLOB.
            cmd.CommandText = "UPDATE app_settings SET value=NULL WHERE key=$key;";
            var nullRefused = false;
            try { _ = cmd.ExecuteNonQuery(); }
            catch (SqliteException error) when (error.SqliteErrorCode == 19) { nullRefused = true; }
            cmd.CommandText = "SELECT typeof(value)||':'||hex(value) FROM app_settings WHERE key=$key;";
            Require(nullRefused && cmd.ExecuteScalar() as string == "blob:0102",
                "current schema itself rejects NULL storage; BLOB remains an invalid present value");
        }
        a.WriteSetting(key, committed!);
        foreach (var bad in new[] { "", " ", "bad\nname", new string('x', 513) })
            Require(a.SetHiddenProviderModel(instance, bad, false, true) is { Applied: false, CurrentIds: null } &&
                a.ReadSetting(key) == committed, "invalid exact model ID never mutates current preference");
        Require(a.SetHiddenProviderModel("unknown/instance", "model", false, true) is { Applied: false, CurrentIds: null } &&
            a.ReadSetting("composer.hiddenModels:unknown/instance") is null &&
            a.SetHiddenProviderModel("empty", "model", false, false) is { Applied: false, CurrentIds: [] } &&
            a.ReadSetting("composer.hiddenModels:empty") is null,
            "invalid instance or no-op absent setting never creates a key");
        Require(a.SetHiddenProviderModel("empty", "model", false, true) is { Applied: true, CurrentIds: ["model"] } &&
            b.ReadHiddenProviderModels("empty").SequenceEqual(["model"]),
            "exact absent local preference starts only on actual explicit changed bit");
        // Exact literal identifiers remain distinct, no normalization, alias
        // promotion or trimming; the explicitly selected model alone changes.
        a.WriteHiddenProviderModels("literal", ["Model", "model", " old "]);
        Require(a.SetHiddenProviderModel("literal", "model", true, false) is { Applied: true, CurrentIds: ["Model", " old "] } &&
            b.ReadHiddenProviderModels("literal").SequenceEqual(["Model", " old "]),
            "case and whitespace of unrelated exact modeled identifiers remain intact");
        Require(a.ReadSetting(key) == committed && a.ReadSetting(otherKey) == otherHidden &&
            a.ReadSetting(otherOrderKey) == otherOrder && a.ReadSetting("fixture.independent") == "untouched",
            "all unrelated exact synthetic state persists after every refusal");
        Console.WriteLine("Native model visibility 563 direct accepted: exact transactional target merge, stale target no-op, frozen order reset, malformed/nontext, actual byte/count bounds and literal identity refusals, untouched independent settings.");
    }
}
