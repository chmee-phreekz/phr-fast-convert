using System.Globalization;
using System.Text.Json.Serialization;

namespace PhrFastConvert.Core;

public enum Quality { Big, Normal, Small }
public enum AudioMode { Passthrough, Aac }
public enum Denoise { Off, Light, Strong }

/// <summary>Ziel eines Presets: eines der beiden besonderen Ziele oder der Name einer Größe aus <see cref="SizeConfig"/>.</summary>
public static class Targets
{
    public const string Original = "Original", AudioOnly = "AudioOnly";
    /// <summary>Namen der eingebauten Größen.</summary>
    public const string Uhd = "UHD", Fhd = "FHD", P900 = "900p", Hd = "HD";
}

/// <summary>Zielgröße und Bitraten in Mbit/s.</summary>
public sealed record VideoTarget(string Name, int Width, int Height, double Big, double Normal, double Small)
{
    public double Mbits(Quality quality) => quality switch { Quality.Big => Big, Quality.Normal => Normal, _ => Small };
}

// Denoise und Superscale sind zuschaltbar und standardmäßig aus.
public sealed record Preset(
    string Target, Quality Quality, AudioMode Audio, string Name = "",
    Denoise Denoise = Denoise.Off, bool Superscale = false, string Color = Preset.DefaultColor,
    FrameRate FrameRate = FrameRate.Original)
{
    public const string DefaultColor = "#454A4C";

    [JsonIgnore] public SizeConfig Config { get; init; } = SizeConfig.Standard;

    public static IReadOnlyList<Preset> Defaults { get; } =
    [
        new(Targets.Fhd, Quality.Small, AudioMode.Aac),
        new(Targets.Fhd, Quality.Big, AudioMode.Passthrough),
        new(Targets.Uhd, Quality.Normal, AudioMode.Aac),
        new(Targets.Hd, Quality.Small, AudioMode.Aac),
        new(Targets.AudioOnly, Quality.Normal, AudioMode.Aac),
        new(Targets.Original, Quality.Small, AudioMode.Aac),
    ];

    [JsonIgnore] public bool IsAudioOnly => Target == Targets.AudioOnly;
    /// <summary>Feste Zielgröße. Fehlt bei „Original“ und „Nur Audio“.</summary>
    [JsonIgnore] public VideoTarget? FixedSize => Config.Find(Target);
    /// <summary>Die Größe wurde aus der Config-Datei entfernt oder umbenannt.</summary>
    [JsonIgnore] public bool SizeIsMissing => FixedSize is null && Target is not (Targets.Original or Targets.AudioOnly);
    [JsonIgnore] public string AutoName => IsAudioOnly ? "Audio MP3" : $"{Target} {Quality.ToString().ToLowerInvariant()}";

    /// <summary>Bitrate in Mbit/s. Bei „Original“ zählt die Stufe, deren Größe dem Video am nächsten kommt.</summary>
    public double MbitsFor(VideoStream video)
    {
        var (w, h) = video.DisplaySize;
        // Breite des 16:9-Rahmens, in den das Bild passt. Hochformat zählt wie Querformat.
        var width = Math.Max(Math.Max(w, h), Math.Min(w, h) * 16.0 / 9);
        return (FixedSize ?? Config.Sizes.MinBy(t => Math.Abs(t.Width - width))!).Mbits(Quality);
    }

    /// <summary>Bitrate für die Anzeige, bei „Original“ als Spanne.</summary>
    [JsonIgnore] public string MbitsText
    {
        get
        {
            if (FixedSize is { } size) return $"{Text(size.Mbits(Quality))} Mbit/s";
            var all = Config.Sizes.Select(t => t.Mbits(Quality)).ToArray();
            return $"{Text(all.Min())}–{Text(all.Max())} Mbit/s";
            static string Text(double mbits) => mbits.ToString("0.###", CultureInfo.CurrentCulture);
        }
    }

    /// <summary>Die wichtigen Einstellungen für den Preset-Knopf, zum Beispiel „1920x1080 25fps“ und „small AAC“.</summary>
    [JsonIgnore] public IReadOnlyList<string> Summary
    {
        get
        {
            if (SizeIsMissing) return ["Größe fehlt in", SizeConfig.FileName];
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
