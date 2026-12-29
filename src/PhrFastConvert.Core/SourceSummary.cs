namespace PhrFastConvert.Core;

/// <summary>Eckdaten des Originals, wie sie neben dem Fortschritt stehen.</summary>
/// <param name="Range">SDR oder HDR, und ob umgerechnet wird.</param>
public sealed record SourceSummary(string Size, string FrameRate, string VideoCodec, string AudioCodec, string Range = "–")
{
    public static readonly SourceSummary Unknown = new("–", "–", "–", "–");

    public static SourceSummary Of(MediaInfo info, Preset? preset = null)
    {
        var audio = info.Audio.Count == 0 ? "–"
            : string.Join(", ", info.Audio.GroupBy(a => Codec(a.Codec)).Select(g => g.Count() > 1 ? $"{g.Count()}× {g.Key}" : g.Key));
        if (info.Video is not { } v) return Unknown with { AudioCodec = audio };
        var (width, height) = v.Rotated ? (v.Height, v.Width) : (v.Width, v.Height);
        var rate = info.IsImage ? "–" : FrameRates.Text(v.FrameRate);
        return new($"{width}x{height}", rate, Codec(v.Codec), audio, !v.IsHdr ? "SDR"
            : info.IsImage || preset is null || preset.IsAudioOnly || FfmpegArguments.KeepsHdr(preset, v) ? "HDR" : "HDR → SDR");
    }

    private static string Codec(string name) => name switch
    {
        "" => "–",
        "h264" => "H.264",
        "hevc" => "H.265",
        "prores" => "ProRes",
        "flv1" => "Sorenson",
        "vp6f" or "vp6a" => "VP6",
        "mpeg4" => "MPEG-4",
        "mpeg2video" => "MPEG-2",
        "vorbis" => "Vorbis",
        "opus" => "Opus",
        _ when name.StartsWith("pcm_", StringComparison.Ordinal) => "PCM",
        _ => name.ToUpperInvariant(),
    };
}
