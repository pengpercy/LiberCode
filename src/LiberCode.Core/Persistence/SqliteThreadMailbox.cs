using System.Text.Json;
using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    internal IReadOnlyList<ThreadDelivery> ReadThreadDeliveries()
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT payload_json FROM thread_deliveries ORDER BY rowid;";
            using var reader = cmd.ExecuteReader();
            var rows = new List<ThreadDelivery>();
            while (reader.Read())
                if (JsonSerializer.Deserialize(reader.GetString(0), ThreadDeliveryJson.Default.ThreadDelivery) is { } row)
                    rows.Add(row);
            return rows;
        }
    }

    internal void WriteThreadDelivery(ThreadDelivery delivery)
    {
        lock (_sync)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO thread_deliveries(run_id, payload_json) VALUES ($id, $json)
                ON CONFLICT(run_id) DO UPDATE SET payload_json = excluded.payload_json;
                """;
            cmd.Parameters.AddWithValue("$id", delivery.RunId);
            cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(delivery, ThreadDeliveryJson.Default.ThreadDelivery));
            cmd.ExecuteNonQuery();
        }
    }
}
