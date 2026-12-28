using System.Text.Json.Serialization;

namespace PhrFastConvert.Core;

public enum Target { Uhd, Fhd, P900, Hd, AudioOnly }
public enum Quality { Big, Normal, Small }
public enum AudioMode { Passthrough, Aac }
public enum Denoise { Off, Light, Strong }

/// <summary>Zielgröße und Bitraten (Mbit/s) in der Reihenfolge Big, Normal, Small.</summary>
public sealed record VideoTarget(string Name, int Width, int Height, int[] Mbits);

// Denoise und Superscale sind zuschaltbar und standardmäßig aus.
public sealed record Preset(
    Target Target, Quality Quality, AudioMode Audio, string Name = "",
    Denoise Denoise = Denoise.Off, bool Superscale = false, string Color = Preset.DefaultColor,
    FrameRate FrameRate = FrameRate.Original)
{
    public const string DefaultColor = "#454A4C";

    public static readonly IReadOnlyDictionary<Target, VideoTarget> VideoTargets = new Dictionary<Target, VideoTarget>
    {
        [Target.Uhd] = new("UHD", 3840, 2160, [40, 30, 20]),
        [Target.Fhd] = new("FHD", 1920, 1080, [25, 14, 8]),
        [Target.P900] = new("900p", 1600, 900, [20, 12, 7]),
        [Target.Hd] = new("HD", 1280, 720, [10, 7, 5]),
    };

    public static IReadOnlyList<Preset> Defaults { get; } =
    [
        new(Target.Fhd, Quality.Small, AudioMode.Aac),
        new(Target.Fhd, Quality.Big, AudioMode.Passthrough),
        new(Target.Uhd, Quality.Normal, AudioMode.Aac),
        new(Target.Hd, Quality.Small, AudioMode.Aac),
        new(Target.AudioOnly, Quality.Normal, AudioMode.Aac),
    ];

    [JsonIgnore] public VideoTarget? Video => VideoTargets.GetValueOrDefault(Target);
    [JsonIgnore] public int VideoMbits => Video?.Mbits[(int)Quality] ?? 0;
    [JsonIgnore] public string AutoName => Video is { } v ? $"{v.Name} {Quality.ToString().ToLowerInvariant()}" : "Audio MP3";
    /// <summary>Die wichtigen Einstellungen für den Preset-Knopf, zum Beispiel „1920x1080 25fps“ und „small AAC“.</summary>
    [JsonIgnore] public IReadOnlyList<string> Summary
    {
        get
        {
            if (Video is not { } v) return ["MP3 192 kbit/s", "normalisiert"];
            var fps = FrameRate == FrameRate.Original ? "Original-fps" : FrameRates.Name(FrameRate) + "fps";
            var extras = new[]
            {
                Denoise switch { Denoise.Light => "Denoise leicht", Denoise.Strong => "Denoise stark", _ => "" },
                Superscale ? "Superscale" : "",
            }.Where(e => e.Length > 0).ToArray();
            string[] lines = [$"{v.Width}x{v.Height} {fps}", $"{Quality.ToString().ToLowerInvariant()} {(Audio == AudioMode.Aac ? "AAC" : "Passthrough")}"];
            return extras.Length > 0 ? [.. lines, string.Join(", ", extras)] : lines;
        }
    }

    [JsonIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Name) ? AutoName : Name.Trim();
}
