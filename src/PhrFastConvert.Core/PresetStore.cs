using System.Text.Json;
using System.Text.Json.Serialization;

namespace PhrFastConvert.Core;

/// <summary>Speichert die fünf Presets als JSON-Datei.</summary>
public sealed class PresetStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "phr-fast-convert", "presets.json");

    public IReadOnlyList<Preset> Load()
    {
        try
        {
            var loaded = JsonSerializer.Deserialize<Preset?[]>(File.ReadAllText(path), Options) ?? [];
            return Preset.Defaults
                .Select((standard, i) => loaded.ElementAtOrDefault(i) is { } p ? p with { Name = p.Name ?? "" } : standard)
                .ToArray();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return Preset.Defaults;
        }
    }

    public void Save(IEnumerable<Preset> presets)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(presets.ToArray(), Options));
        File.Move(temp, path, overwrite: true);
    }
}
