using System.Globalization;

namespace PhrFastConvert.Core;

public static class FfmpegArguments
{
    public const double PeakTargetDb = -3.0;

    // Diese Formate dürfen unverändert in eine MP4-Datei. Alles andere, vor allem PCM, wird zu AAC.
    private static readonly HashSet<string> Mp4AudioCodecs =
        ["aac", "ac3", "eac3", "mp3", "mp2", "alac", "dts", "opus", "flac"];

    public static bool IsAudioOnly(Preset preset, MediaInfo info) => preset.Video is null || info.Video is null;

    public static bool CanCopy(AudioStream audio) => Mp4AudioCodecs.Contains(audio.Codec);

    /// <summary>Tonspuren, die in die Zieldatei kommen. MP3 kann nur eine Spur enthalten.</summary>
    public static IReadOnlyList<AudioStream> OutputTracks(Preset preset, MediaInfo info) =>
        IsAudioOnly(preset, info) ? info.Audio.Take(1).ToArray() : info.Audio;

    public static bool NeedsEncoding(Preset preset, MediaInfo info, AudioStream audio) =>
        IsAudioOnly(preset, info) || preset.Audio == AudioMode.Aac || !CanCopy(audio);

    /// <summary>Breiter als 16:9: Breite fest. Schmaler: Höhe fest. Immer gerade Werte und quadratische Pixel.</summary>
    public static (int Width, int Height) FitSize(VideoTarget target, double aspect) =>
        aspect >= (double)target.Width / target.Height
            ? (target.Width, Even(target.Width / aspect))
            : (Even(target.Height * aspect), target.Height);

    public static IReadOnlyList<string> MeasurePeak(string source, AudioStream audio) =>
    [
        "-hide_banner", "-nostdin", "-nostats", "-vn", "-sn", "-dn", "-i", FileUrl(source),
        "-map", $"0:{audio.Index}",
        "-af", StereoFilter(audio) + ",astats=measure_perchannel=none:measure_overall=Peak_level",
        "-f", "null", "-",
    ];

    /// <param name="peaksDb">Gemessener Spitzenpegel je Tonspur, Schlüssel ist der Stream-Index.</param>
    public static IReadOnlyList<string> Convert(
        string source, string destination, Preset preset, MediaInfo info, IReadOnlyDictionary<int, double> peaksDb)
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-nostats", "-loglevel", "error", "-progress", "pipe:1", "-y", "-i", FileUrl(source) };
        var audioOnly = IsAudioOnly(preset, info);

        if (!audioOnly)
        {
            var rate = preset.VideoMbits;
            args.AddRange(["-map", $"0:{info.Video!.Index}", "-vf", VideoFilter(preset.Video!, info.Video)]);
            args.AddRange(["-c:v", "libx264", "-preset", "medium", "-profile:v", "high", "-pix_fmt", "yuv420p"]);
            args.AddRange(["-b:v", $"{rate}M", "-maxrate", $"{rate * 3 / 2}M", "-bufsize", $"{rate * 2}M"]);
            if (ConvertsToBt709(info.Video))
                args.AddRange(["-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv"]);
        }

        var tracks = OutputTracks(preset, info);
        for (var i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            args.AddRange(["-map", $"0:{track.Index}"]);
            if (!NeedsEncoding(preset, info, track))
            {
                args.AddRange([$"-c:a:{i}", "copy"]);
                continue;
            }
            var gain = Gain(peaksDb.GetValueOrDefault(track.Index, double.NegativeInfinity));
            args.AddRange([$"-filter:a:{i}", $"{StereoFilter(track)},volume={gain}dB:precision=float"]);
            args.AddRange([$"-c:a:{i}", audioOnly ? "libmp3lame" : "aac", $"-b:a:{i}", audioOnly ? "192k" : "160k"]);
        }

        args.AddRange(audioOnly ? ["-f", "mp3"] : ["-movflags", "+faststart", "-f", "mp4"]);
        args.Add(FileUrl(destination));
        return args;
    }

    private static string VideoFilter(VideoTarget target, VideoStream video)
    {
        var (w, h) = FitSize(target, video.DisplayAspect);
        // Feste Reihenfolge: Denoising gehört später ganz nach vorn, vor jeden anderen Arbeitsschritt.
        var deinterlace = video.Interlaced ? "bwdif," : "";
        var color = ConvertsToBt709(video) ? $":in_color_matrix={InputMatrix(video)}:out_color_matrix=bt709:out_range=tv" : "";
        return $"{deinterlace}scale={w}:{h}:flags=lanczos{color},setsar=1";
    }

    // HDR- und BT.2020-Material behält seine Farbkennung.
    private static bool ConvertsToBt709(VideoStream v) =>
        !v.Matrix.StartsWith("bt2020", StringComparison.Ordinal) && v.Transfer is not ("smpte2084" or "arib-std-b67");

    private static string InputMatrix(VideoStream v) => v.Matrix switch
    {
        "bt709" => "bt709",
        "smpte170m" or "bt470bg" => "bt601",
        "smpte240m" => "smpte240m",
        "fcc" => "fcc",
        // Ohne Kennung gilt die übliche Regel: SD ist BT.601, ab 720 Zeilen BT.709.
        _ => Math.Min(v.Width, v.Height) >= 720 ? "bt709" : "bt601",
    };

    private static string StereoFilter(AudioStream audio) =>
        "aformat=sample_fmts=fltp:channel_layouts=stereo"
        + (audio.SampleRate is 32000 or 44100 or 48000 ? "" : ",aresample=48000");

    private static string Gain(double peakDb) =>
        (double.IsFinite(peakDb) ? PeakTargetDb - peakDb : 0).ToString("0.00", CultureInfo.InvariantCulture);

    private static int Even(double value) => Math.Max(2, (int)Math.Round(value / 2) * 2);

    // Mit "file:" kann kein Dateiname als Protokoll oder Option missverstanden werden.
    private static string FileUrl(string path) => "file:" + path;
}
