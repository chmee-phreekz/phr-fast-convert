using System.Globalization;

namespace PhrFastConvert.Core;

public static class FfmpegArguments
{
    public const double PeakTargetDb = -3.0;

    // Diese Formate dürfen unverändert in eine MP4-Datei. Alles andere, vor allem PCM, wird zu AAC.
    private static readonly HashSet<string> Mp4AudioCodecs =
        ["aac", "ac3", "eac3", "mp3", "mp2", "alac", "dts", "opus", "flac"];

    public static bool IsAudioOnly(Preset preset, MediaInfo info) => preset.IsAudioOnly || info.Video is null;

    /// <summary>Tonformat ohne Bild. Audiodateien auf einem Video-Preset werden MP3.</summary>
    private static AudioFormat FormatOf(Preset preset) => preset.IsAudioOnly ? preset.AudioFormat : AudioFormat.Mp3;

    /// <summary>Dateiendung der neuen Datei.</summary>
    public static string Extension(Preset preset, MediaInfo info) =>
        !IsAudioOnly(preset, info) ? ".mp4" : FormatOf(preset) switch { AudioFormat.Aac => ".m4a", AudioFormat.Opus => ".opus", _ => ".mp3" };

    public static bool CanCopy(AudioStream audio) => Mp4AudioCodecs.Contains(audio.Codec);

    /// <summary>Tonspuren, die in die Zieldatei kommen. Bei „Nur Audio“ ist es nur eine.</summary>
    public static IReadOnlyList<AudioStream> OutputTracks(Preset preset, MediaInfo info) =>
        IsAudioOnly(preset, info) ? info.Audio.Take(1).ToArray() : info.Audio;

    public static bool NeedsEncoding(Preset preset, MediaInfo info, AudioStream audio) =>
        IsAudioOnly(preset, info) || preset.Audio == AudioMode.Aac || !CanCopy(audio);

    /// <summary>Breiter als 16:9: Breite fest. Schmaler: Höhe fest. Immer gerade Werte und quadratische Pixel.</summary>
    public static (int Width, int Height) FitSize(VideoTarget target, double aspect) =>
        aspect >= (double)target.Width / target.Height
            ? (target.Width, Even(target.Width / aspect))
            : (Even(target.Height * aspect), target.Height);

    /// <summary>Größe der Zieldatei. „Original“ ändert nichts, H.264 braucht nur gerade Werte.</summary>
    public static (int Width, int Height) OutputSize(Preset preset, VideoStream video, bool image = false)
    {
        if (preset.FixedSize is { } target) return FitSize(target, video.DisplayAspect);
        var (w, h) = video.DisplaySize;
        return image ? (w, h) : (Math.Max(2, w / 2 * 2), Math.Max(2, h / 2 * 2));
    }

    public static IReadOnlyList<string> MeasurePeak(string source, AudioStream audio) =>
    [
        "-hide_banner", "-nostdin", "-nostats", "-vn", "-sn", "-dn", "-i", FileUrl(source),
        "-map", $"0:{audio.Index}",
        "-af", StereoFilter(audio) + ",astats=measure_perchannel=none:measure_overall=Peak_level",
        "-f", "null", "-",
    ];

    private static readonly string[] Quiet = ["-hide_banner", "-nostdin", "-loglevel", "error"];

    /// <summary>Einzelbild als rohes RGBA. FFmpeg dreht Fotos dabei nach ihrer EXIF-Angabe.</summary>
    public static IReadOnlyList<string> DecodeImage(string source, bool deep) =>
        [.. Quiet, "-i", FileUrl(source), "-map", "0:v:0", "-frames:v", "1",
            "-vf", "scale=flags=bicubic+accurate_rnd+full_chroma_int+full_chroma_inp", "-pix_fmt", deep ? "rgba64le" : "rgba", "-f", "rawvideo", "pipe:1"];

    /// <summary>Winziger Ausschnitt als PNG. Darin steckt das Farbprofil des Originals.</summary>
    public static IReadOnlyList<string> ExtractProfile(string source) =>
        [.. Quiet, "-i", FileUrl(source), "-map", "0:v:0", "-frames:v", "1", "-vf", "crop=1:1:0:0:exact=1", "-c:v", "png", "-f", "image2pipe", "pipe:1"];

    // cas schärft Kanten mit wenig Kontrast stärker als harte. So entstehen keine Säume wie beim klassischen unsharp.
    private static string? SharpenFilter(Sharpen level) => level switch { Sharpen.Light => "cas=0.4", Sharpen.Medium => "cas=0.8", _ => null };

    public static IReadOnlyList<string> EncodePng(RawImage image, bool transparent, Sharpen sharpen = Sharpen.Off) =>
        [.. Quiet, "-f", "rawvideo", "-pix_fmt", image.Deep ? "rgba64le" : "rgba", "-s", $"{image.Width}x{image.Height}", "-i", "pipe:0",
            // Nur die Farben werden geschärft, die Deckkraft bleibt.
            .. SharpenFilter(sharpen) is { } filter ? (string[])["-vf", $"format={(image.Deep ? "gbrap16le" : "gbrap")},{filter}:planes=7"] : [],
            "-frames:v", "1", "-c:v", "png", "-pred", "mixed", "-pix_fmt", (image.Deep, transparent) switch
            {
                (true, true) => "rgba64be", (true, false) => "rgb48be", (false, true) => "rgba", _ => "rgb24",
            }, "-f", "image2pipe", "pipe:1"];

    /// <summary>Erster Teil beim Superscaling: Original entrauschen, Halbbilder auflösen, als rohes RGB ausgeben.</summary>
    public static IReadOnlyList<string> DecodeRaw(string source, VideoStream video, DenoiseFilter? denoise, string rate)
    {
        var (w, h) = video.DisplaySize;
        return
        [
            "-hide_banner", "-nostdin", "-nostats", "-loglevel", "error", .. denoise?.GlobalArguments ?? [],
            "-i", FileUrl(source), "-map", $"0:{video.Index}", "-vf",
            FirstSteps(video, denoise) + $"fps={rate}:start_time=0,"
                + $"scale={w}:{h}:flags=lanczos+accurate_rnd+full_chroma_int:in_color_matrix={InputMatrix(video)}:out_range=pc,format=rgb24",
            "-f", "rawvideo", "pipe:1",
        ];
    }

    /// <summary>
    /// Bildrate für das Superscaling. Es rechnet nie mehr Bilder als nötig: Zusätzliche Bilder entstehen erst beim Kodieren.
    /// </summary>
    public static string SuperscaleRate(Preset preset, VideoStream video)
    {
        var target = FrameRates.Target(preset.FrameRate, video);
        // bwdif macht aus jedem Halbbild ein ganzes Bild und verdoppelt so die verfügbaren Bilder.
        var available = FrameRates.Value(video.FrameRate) * (video.Interlaced ? 2 : 1);
        return FrameRates.Value(target) <= available ? target : video.FrameRate;
    }

    /// <param name="peaksDb">Gemessener Spitzenpegel je Tonspur, Schlüssel ist der Stream-Index.</param>
    /// <param name="raw">Gesetzt beim Superscaling: Das Bild kommt vergrößert über die Standardeingabe statt aus der Datei.</param>
    public static IReadOnlyList<string> Convert(
        string source, string destination, Preset preset, MediaInfo info, IReadOnlyDictionary<int, double> peaksDb,
        DenoiseFilter? denoise = null, RawPicture? raw = null, GpuEncoder? encoder = null)
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-nostats", "-loglevel", "error", "-progress", "pipe:1", "-y" };
        var audioOnly = IsAudioOnly(preset, info);
        if (raw is not null)
            args.AddRange(["-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{raw.Width}x{raw.Height}", "-framerate", raw.FrameRate, "-i", "pipe:0"]);
        else if (denoise is not null && !audioOnly)
            args.AddRange(denoise.GlobalArguments);
        args.AddRange(["-i", FileUrl(source)]);
        var original = raw is null ? 0 : 1;

        if (!audioOnly)
        {
            var rate = preset.MbitsFor(info.Video!);
            args.AddRange(["-map", raw is null ? $"0:{info.Video!.Index}" : "0:0", "-vf", VideoFilter(preset, info.Video!, denoise, raw), "-fps_mode", "cfr"]);
            args.AddRange(VideoEncoder(encoder, rate));
            if (ConvertsToBt709(info.Video!))
                args.AddRange(["-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv"]);
        }

        var tracks = OutputTracks(preset, info);
        for (var i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            args.AddRange(["-map", $"{original}:{track.Index}"]);
            if (!NeedsEncoding(preset, info, track))
            {
                args.AddRange([$"-c:a:{i}", "copy"]);
                continue;
            }
            var gain = Gain(peaksDb.GetValueOrDefault(track.Index, double.NegativeInfinity));
            args.AddRange([$"-filter:a:{i}", $"{StereoFilter(track)},volume={gain}dB:precision=float"]);
            var audioEncoder = !audioOnly ? "aac" : FormatOf(preset) switch { AudioFormat.Aac => "aac", AudioFormat.Opus => "libopus", _ => "libmp3lame" };
            args.AddRange([$"-c:a:{i}", audioEncoder, $"-b:a:{i}", audioOnly ? $"{Preset.Kbits(FormatOf(preset))}k" : "160k"]);
            if (audioEncoder == "libopus") args.AddRange([$"-ar:a:{i}", "48000"]); // Opus kennt kein 44,1 kHz
        }

        args.AddRange(!audioOnly ? ["-movflags", "+faststart", "-f", "mp4"] : FormatOf(preset) switch
        {
            AudioFormat.Aac => ["-movflags", "+faststart", "-f", "ipod"],
            AudioFormat.Opus => ["-f", "opus"],
            _ => ["-f", "mp3"],
        });
        args.Add(FileUrl(destination));
        return args;
    }

    /// <summary>Codec, Bitrate und Format des Videos.</summary>
    /// <param name="gpu">Null nimmt x264 auf der CPU.</param>
    public static IReadOnlyList<string> VideoEncoder(GpuEncoder? gpu, double mbits) =>
    [
        "-c:v", gpu?.Codec ?? "libx264", .. gpu?.Options ?? ["-preset", "medium"], "-profile:v", "high", "-g", "250", "-pix_fmt", gpu?.PixelFormat ?? "yuv420p",
        "-b:v", Kbits(mbits), "-maxrate", Kbits(mbits * 1.5), "-bufsize", Kbits(mbits * 2),
    ];

    // Feste Reihenfolge: Denoising steht ganz vorn, vor jedem anderen Arbeitsschritt.
    private static string FirstSteps(VideoStream video, DenoiseFilter? denoise) =>
        (denoise is null ? "" : denoise.Filter + ",") + (video.Interlaced ? "bwdif," : "");

    private static string VideoFilter(Preset preset, VideoStream video, DenoiseFilter? denoise, RawPicture? raw)
    {
        var (w, h) = OutputSize(preset, video);
        // Die Zieldatei hat immer eine konstante Bildrate, auch bei „Wie Original“.
        var fps = $"fps={FrameRates.Target(preset.FrameRate, video)}:start_time=0,";
        // Ganz am Ende und nur die Helligkeit. Ohne festes Format könnte FFmpeg vorher nach RGB und danach mit falscher Matrix zurück wandeln.
        var end = (SharpenFilter(preset.Sharpen) is { } sharpen ? $",format=yuv420p,{sharpen}:planes=1" : "") + ",setsar=1";
        if (raw is not null) return $"{fps}scale={w}:{h}:flags=lanczos+accurate_rnd:out_color_matrix=bt709:out_range=tv{end}";
        var color = ConvertsToBt709(video) ? $":in_color_matrix={InputMatrix(video)}:out_color_matrix=bt709:out_range=tv" : "";
        return $"{FirstSteps(video, denoise)}{fps}scale={w}:{h}:flags=lanczos{color}{end}";
    }

    // HDR- und BT.2020-Material behält seine Farbkennung.
    internal static bool ConvertsToBt709(VideoStream v) =>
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

    private static string Kbits(double mbits) => ((long)Math.Round(mbits * 1000)).ToString(CultureInfo.InvariantCulture) + "k";

    private static int Even(double value) => Math.Max(2, (int)Math.Round(value / 2) * 2);

    // Mit "file:" kann kein Dateiname als Protokoll oder Option missverstanden werden.
    private static string FileUrl(string path) => "file:" + path;
}
