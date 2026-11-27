using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.Data;

/// <summary>Stores <see cref="TrackerSettings"/> as one JSON document; unknown or missing properties fall back to defaults.</summary>
internal sealed class SettingsStore(SqliteDatabase db) : ISettingsStore
{
    internal const string Key = "tracker_settings";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public Task<TrackerSettings> GetAsync(CancellationToken ct = default) =>
        db.ReadAsync(c => Deserialize(c.QuerySingleOrDefault<string>("SELECT value FROM setting WHERE key = @Key", new { Key })), ct);

    public Task SaveAsync(TrackerSettings settings, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var json = JsonSerializer.Serialize(settings, Options);
        return db.WriteAsync((c, tx) => c.Execute(
            "INSERT INTO setting (key, value) VALUES (@Key, @json) ON CONFLICT (key) DO UPDATE SET value = excluded.value",
            new { Key, json }, tx), ct);
    }

    internal static TrackerSettings Deserialize(string? json)
    {
        var defaults = new TrackerSettings();
        if (string.IsNullOrWhiteSpace(json))
        {
            return defaults;
        }

        TrackerSettings? loaded;
        try
        {
            loaded = JsonSerializer.Deserialize<TrackerSettings>(json, Options);
        }
        catch (JsonException)
        {
            // A corrupt or incompatible document must not keep the app from starting.
            return defaults;
        }

        if (loaded is null)
        {
            return defaults;
        }

        // Explicit nulls in the document would break non-nullable collections.
        return loaded with
        {
            Activities = loaded.Activities ?? defaults.Activities,
            DisabledCollectors = loaded.DisabledCollectors ?? defaults.DisabledCollectors,
            ManualTimerHotkey = loaded.ManualTimerHotkey ?? defaults.ManualTimerHotkey,
        };
    }
}
