using System.Text.Json;
using System.Text.Json.Serialization;

namespace PhrFastConvert.Core;

/// <summary>Speichert die sechs Presets als JSON-Datei.</summary>
public sealed class PresetStore(string path, SizeConfig? config = null)
{
    private readonly SizeConfig _config = config ?? SizeConfig.Standard;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new DenoiseConverter(), new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "phr-fast-convert", "presets.json");

    public IReadOnlyList<Preset> Load()
    {
        try
        {
            var loaded = JsonSerializer.Deserialize<Preset?[]>(File.ReadAllText(path), Options) ?? [];
            return Preset.Defaults
                .Select((standard, i) => loaded.ElementAtOrDefault(i) is { } p ? Repair(p) : standard with { Config = _config })
                .ToArray();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return Preset.Defaults.Select(p => p with { Config = _config }).ToArray();
        }
    }

    private Preset Repair(Preset p) => p with
    {
        Config = _config,
        // Bis v0.53 hieß die Größe 900p in der Datei „P900“.
        Target = p.Target == "P900" ? Targets.P900 : _config.Find(p.Target ?? Targets.Fhd)?.Name ?? p.Target ?? Targets.Fhd,
        Name = p.Name ?? "",
        Color = HexColor.TryNormalize(p.Color, out var hex) ? hex : Preset.DefaultColor,
    };

    public void Save(IEnumerable<Preset> presets)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(presets.ToArray(), Options));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Die Stufe „Light“ gab es bis v0.63. Gespeicherte Presets damit bekommen „Fast“, statt dass die ganze Datei unlesbar wird.</summary>
    private sealed class DenoiseConverter : JsonConverter<Denoise>
    {
        public override Denoise Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            var name = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            if (string.Equals(name, "Light", StringComparison.OrdinalIgnoreCase)) return Denoise.Fast;
            return Enum.GetValues<Denoise>().Select(d => (Denoise?)d).FirstOrDefault(d => string.Equals(d.ToString(), name, StringComparison.OrdinalIgnoreCase))
                ?? throw new JsonException();
        }

        public override void Write(Utf8JsonWriter writer, Denoise value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }
}
