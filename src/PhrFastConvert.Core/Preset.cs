using System.Text.Json.Serialization;

namespace PhrFastConvert.Core;

public enum Target { Original, Uhd, Fhd, P900, Hd, AudioOnly }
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

    [JsonIgnore] public bool IsAudioOnly => Target == Target.AudioOnly;
    /// <summary>Feste Zielgröße. Fehlt bei „Original“ und „Nur Audio“.</summary>
    [JsonIgnore] public VideoTarget? FixedSize => VideoTargets.GetValueOrDefault(Target);
    [JsonIgnore] public string AutoName => IsAudioOnly ? "Audio MP3" : $"{FixedSize?.Name ?? "Original"} {Quality.ToString().ToLowerInvariant()}";

    /// <summary>Bitrate in Mbit/s. Bei „Original“ zählt die Stufe, deren Größe dem Video am nächsten kommt.</summary>
    public int MbitsFor(VideoStream video)
    {
        var (w, h) = video.DisplaySize;
        // Breite des 16:9-Rahmens, in den das Bild passt. Hochformat zählt wie Querformat.
        var width = Math.Max(Math.Max(w, h), Math.Min(w, h) * 16.0 / 9);
        return (FixedSize ?? VideoTargets.Values.MinBy(t => Math.Abs(t.Width - width))!).Mbits[(int)Quality];
    }

    /// <summary>Bitrate für die Anzeige, bei „Original“ als Spanne.</summary>
    [JsonIgnore] public string MbitsText
    {
        get
        {
            if (FixedSize is { } size) return $"{size.Mbits[(int)Quality]} Mbit/s";
            var all = VideoTargets.Values.Select(t => t.Mbits[(int)Quality]).ToArray();
            return $"{all.Min()}–{all.Max()} Mbit/s";
        }
    }

    /// <summary>Die wichtigen Einstellungen für den Preset-Knopf, zum Beispiel „1920x1080 25fps“ und „small AAC“.</summary>
    [JsonIgnore] public IReadOnlyList<string> Summary
    {
        get
        {
            if (IsAudioOnly) return ["MP3 192 kbit/s", "normalisiert"];
            var size = FixedSize is { } s ? $"{s.Width}x{s.Height}" : "Originalgröße";
            var fps = FrameRate == FrameRate.Original ? "Original-fps" : FrameRates.Name(FrameRate) + "fps";
            var extras = new[]
            {
                Denoise switch { Denoise.Light => "Denoise leicht", Denoise.Strong => "Denoise stark", _ => "" },
                Superscale && FixedSize is not null ? "Superscale" : "",
            }.Where(e => e.Length > 0).ToArray();
            string[] lines = [FixedSize is null && FrameRate == FrameRate.Original ? "Originalgröße und -fps" : $"{size} {fps}", $"{Quality.ToString().ToLowerInvariant()} {(Audio == AudioMode.Aac ? "AAC" : "Passthrough")}"];
            return extras.Length > 0 ? [.. lines, string.Join(", ", extras)] : lines;
        }
    }

    [JsonIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Name) ? AutoName : Name.Trim();
}
