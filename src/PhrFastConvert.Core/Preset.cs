using System.Globalization;
using System.Text.Json.Serialization;

namespace PhrFastConvert.Core;

public enum Quality { Big, Normal, Small }
public enum AudioMode { Passthrough, Aac }
/// <summary>Format für „Nur Audio“.</summary>
public enum AudioFormat { Mp3, Aac, Opus }
public enum VideoEncoder { Cpu, Gpu }
/// <summary>Videoformat. Nur mit 10 Bit bleibt HDR erhalten.</summary>
public enum VideoCodec { X264, X265, X265TenBit }
public enum Sharpen { Off, Light, Medium }
public enum Denoise { Off, Fast, Light, Strong }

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

// Denoise, Superscale und Sharpen sind zuschaltbar und standardmäßig aus.
public sealed record Preset(
    string Target, Quality Quality, AudioMode Audio, string Name = "",
    Denoise Denoise = Denoise.Off, bool Superscale = false, string Color = Preset.DefaultColor,
    FrameRate FrameRate = FrameRate.Original, AudioFormat AudioFormat = AudioFormat.Mp3,
    Sharpen Sharpen = Sharpen.Off, VideoEncoder Encoder = VideoEncoder.Cpu, VideoCodec Codec = VideoCodec.X264)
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
    [JsonIgnore] public string AutoName => IsAudioOnly ? $"Audio {FormatName(AudioFormat)}" : $"{Target} {Quality.ToString().ToLowerInvariant()}";

    private static string FormatName(AudioFormat format) => format switch { AudioFormat.Aac => "AAC", AudioFormat.Opus => "Opus", _ => "MP3" };

    public static string Describe(VideoCodec codec) => codec switch { VideoCodec.X265 => "x265 8-bit", VideoCodec.X265TenBit => "x265 10-bit", _ => "x264" };

    /// <summary>Bitrate von „Nur Audio“ in kbit/s.</summary>
    public static int Kbits(AudioFormat format) => format == AudioFormat.Opus ? 160 : 192;

    /// <summary>Zum Beispiel „Opus 160 kbit/s“.</summary>
    public static string Describe(AudioFormat format) => $"{FormatName(format)} {Kbits(format)} kbit/s";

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
        }
    }

    private static string Text(double mbits) => mbits.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Die wichtigen Einstellungen für den Preset-Knopf, zum Beispiel „1920x1080@25p“ und „8 Mbit/s AAC“.</summary>
    [JsonIgnore] public IReadOnlyList<string> Summary => SummaryFor(null);

    /// <param name="source">Die Datei, die gerade läuft. Mit ihr stehen statt „orig“ die echten Werte da.</param>
    public IReadOnlyList<string> SummaryFor(MediaInfo? source)
    {
        if (SizeIsMissing) return ["Size missing in", SizeConfig.FileName];
        if (IsAudioOnly) return [Describe(AudioFormat), "normalized"];
        var video = source is { IsImage: false } ? source.Video : null;

        var fps = FrameRate != FrameRate.Original ? FrameRates.Name(FrameRate) + "p"
            : video is not null ? FrameRates.Text(video.FrameRate) + "p" : "orig";
        var size = FixedSize is { } s ? $"{s.Width}x{s.Height}" : "Original";
        if (FixedSize is null && video is not null)
        {
            var (w, h) = FfmpegArguments.OutputSize(this, video);
            size = $"{w}x{h}";
        }
        var picture = FixedSize is null && fps == "orig" ? "Original size and fps" : $"{size}@{fps}";
        var bitrate = video is null ? MbitsText : $"{Text(MbitsFor(video))} Mbit/s";
        var extras = new[]
        {
            $"{(Encoder == VideoEncoder.Gpu ? "GPU " : "")}{(Codec != VideoCodec.X264 ? Describe(Codec) : "")}".Trim(),
            Denoise switch { Denoise.Fast => "Denoise fast", Denoise.Light => "Denoise light", Denoise.Strong => "Denoise strong", _ => "" },
            Superscale && FixedSize is not null ? "Superscale" : "",
            Sharpen switch { Sharpen.Light => "Sharpen light", Sharpen.Medium => "Sharpen medium", _ => "" },
        }.Where(e => e.Length > 0).ToArray();
        string[] lines = [picture, $"{bitrate} {(Audio == AudioMode.Aac ? "AAC" : "Passthrough")}"];
        return extras.Length > 0 ? [.. lines, string.Join(", ", extras)] : lines;
    }

    [JsonIgnore] public string DisplayName => string.IsNullOrWhiteSpace(Name) ? AutoName : Name.Trim();
}
