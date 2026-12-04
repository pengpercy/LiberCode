using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiberCode.Core.Projects;

/// <summary>Manual, device-local order for the named project selector in Settings.</summary>
public static class ProjectPickerOrder
{
    public const string SettingKey = "projects.settingsPickerOrder";

    public static string[] Read(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        try { return Complete(JsonSerializer.Deserialize(raw, ProjectPickerOrderJson.Default.StringArray) ?? [], []); }
        catch (JsonException) { return []; }
    }

    public static string Write(string[] order) => JsonSerializer.Serialize(order, ProjectPickerOrderJson.Default.StringArray);

    // Keep known saved IDs even if their project is temporarily unavailable.
    // Append new IDs in deterministic caller-supplied fallback order.
    public static string[] Complete(IEnumerable<string> saved, IEnumerable<string> fallback) =>
        saved.Concat(fallback).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();

    public static string[] Swap(string[] complete, string selectedId, string neighborId)
    {
        var selected = Array.IndexOf(complete, selectedId);
        var neighbor = Array.IndexOf(complete, neighborId);
        if (selected < 0 || neighbor < 0 || selected == neighbor) return complete;
        var updated = (string[])complete.Clone();
        (updated[selected], updated[neighbor]) = (updated[neighbor], updated[selected]);
        return updated;
    }
}

[JsonSerializable(typeof(string[]))]
internal partial class ProjectPickerOrderJson : JsonSerializerContext;
