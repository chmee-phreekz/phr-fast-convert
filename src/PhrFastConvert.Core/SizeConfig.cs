using System.Text.Json;
using System.Text.Json.Serialization;

namespace PhrFastConvert.Core;

/// <summary>Größen und Bitraten. Sie stehen in einer Datei, die man von Hand ändern kann.</summary>
public sealed class SizeConfig
{
    public const string FileName = "config.json";

    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(PresetStore.DefaultPath)!, FileName);

    /// <summary>Die eingebauten Werte.</summary>
    public static SizeConfig Standard { get; } = new(
    [
        new("UHD", 3840, 2160, 40, 30, 20),
        new("FHD", 1920, 1080, 25, 14, 8),
        new("900p", 1600, 900, 20, 12, 7),
        new("HD", 1280, 720, 10, 7, 5),
    ]);

    private SizeConfig(IReadOnlyList<VideoTarget> sizes, string error = "") => (Sizes, Error) = (sizes, error);

    public IReadOnlyList<VideoTarget> Sizes { get; }

    /// <summary>Hinweis für den Benutzer, leer wenn alles in Ordnung ist.</summary>
    public string Error { get; }

    public VideoTarget? Find(string name) => Sizes.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Liest die Datei. Fehlt sie, entsteht sie neu. Ist sie fehlerhaft, bleibt sie unverändert und es gelten die eingebauten Werte.</summary>
    public static SizeConfig Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                TryCreate(path);
                return Standard;
            }
            var sizes = JsonSerializer.Deserialize<Content>(File.ReadAllText(path), Options)?.Sizes;
            Check(sizes);
            return new(sizes!);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            var reason = e switch
            {
                JsonException { LineNumber: { } line } => $"error in line {line + 1}",
                JsonException => "the structure is wrong",
                _ => e.Message.TrimEnd('.'),
            };
            return new(Standard.Sizes, $"{FileName} could not be read: {reason}. The built-in sizes and bitrates are used instead.");
        }
    }

    private static void Check(IReadOnlyList<VideoTarget?>? sizes)
    {
        if (sizes is null || sizes.Count == 0) throw new FormatException("the list “sizes” is missing or empty");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Targets.Original, Targets.AudioOnly };
        foreach (var size in sizes)
        {
            if (size is null || string.IsNullOrWhiteSpace(size.Name)) throw new FormatException("a size has no name");
            if (!names.Add(size.Name)) throw new FormatException($"the name “{size.Name}” is already taken");
            if (!IsLength(size.Width) || !IsLength(size.Height))
                throw new FormatException($"“{size.Name}” needs even values from 16 to 16384 for width and height");
            if (new[] { size.Big, size.Normal, size.Small }.Any(m => m is not (>= 0.1 and <= 1000)))
                throw new FormatException($"“{size.Name}” needs bitrates from 0.1 to 1000 Mbit/s");
        }
        static bool IsLength(int value) => value is >= 16 and <= 16384 && value % 2 == 0;
    }

    private static void TryCreate(string path)
    {
        var lines = Standard.Sizes.Select(s =>
            FormattableString.Invariant($"    {{ \"name\": \"{s.Name}\", \"width\": {s.Width}, \"height\": {s.Height}, \"big\": {s.Big}, \"normal\": {s.Normal}, \"small\": {s.Small} }}"));
        var text = $$"""
            // Sizes and bitrates (Mbit/s) for phr-fast-convert. Changes take effect the next time the app starts.
            // Delete this file to get it back with the built-in values.
            {
              "sizes": [
            {{string.Join("," + Environment.NewLine, lines)}}
              ]
            }

            """;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Ohne Datei gelten dieselben Werte. */ }
    }

    // Unbekannte Namen sind fast immer Tippfehler und sollen auffallen.
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        RespectRequiredConstructorParameters = true,
    };

    private sealed record Content(IReadOnlyList<VideoTarget> Sizes);
}
