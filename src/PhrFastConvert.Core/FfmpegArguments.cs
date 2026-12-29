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
    public static IReadOnlyList<string> DecodeRaw(string source, Preset preset, VideoStream video, DenoiseFilter? denoise, string rate)
    {
        var (w, h) = video.DisplaySize;
        return
        [
            "-hide_banner", "-nostdin", "-nostats", "-loglevel", "error", .. denoise?.GlobalArguments ?? [],
            "-i", FileUrl(source), "-map", $"0:{video.Index}", "-vf",
            FirstSteps(video, denoise) + $"fps={rate}:start_time=0,{(ToneMaps(preset, video) ? ToneMap(video) + "," : "")}"
                + $"scale={w}:{h}:flags=lanczos+accurate_rnd+full_chroma_int:in_color_matrix={(ToneMaps(preset, video) ? "bt709" : InputMatrix(video))}:out_range=pc,"
                + $"format={RawFormat(IsTenBit(preset))}",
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
            args.AddRange(["-f", "rawvideo", "-pix_fmt", RawFormat(raw.Deep), "-s", $"{raw.Width}x{raw.Height}", "-framerate", raw.FrameRate, "-i", "pipe:0"]);
        else if (denoise is not null && !audioOnly)
            args.AddRange(denoise.GlobalArguments);
        args.AddRange(["-i", FileUrl(source)]);
        var original = raw is null ? 0 : 1;

        if (!audioOnly)
        {
            var rate = preset.MbitsFor(info.Video!);
            var video = info.Video!;
            var filter = VideoFilter(preset, video, denoise, raw);
            args.AddRange(raw is not null && KeepsHdr(preset, video)
                ? ["-filter_complex", $"[0:0]{filter}[picture];{HdrMetadata(preset, video)}", "-map", "[video]"]
                : ["-map", raw is null ? $"0:{video.Index}" : "0:0", "-vf", filter]);
            args.AddRange(["-fps_mode", "cfr"]);
            args.AddRange(VideoEncoder(encoder, preset.Codec, rate));
            if (ConvertsToBt709(preset, video))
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
    /// <param name="gpu">Null nimmt x264 oder x265 auf der CPU.</param>
    public static IReadOnlyList<string> VideoEncoder(GpuEncoder? gpu, VideoCodec codec, double mbits)
    {
        var (h265, deep) = (codec != VideoCodec.X264, codec == VideoCodec.X265TenBit);
        return
        [
            "-c:v", gpu is not null ? (h265 ? "hevc_" : "h264_") + gpu.Suffix : h265 ? "libx265" : "libx264",
            .. gpu?.Options ?? ["-preset", "medium"],
            // Dolby Vision gilt nur für das unveränderte Bild und fällt deshalb weg.
            .. gpu is null && h265 ? (string[])["-x265-params", "log-level=error", "-dolbyvision", "0"] : [],
            "-profile:v", deep ? "main10" : h265 ? "main" : "high", "-g", "250",
            "-pix_fmt", (gpu, deep) switch { (null, true) => "yuv420p10le", (null, false) => "yuv420p", (_, true) => "p010le", _ => gpu.PixelFormat },
            "-b:v", Kbits(mbits), "-maxrate", Kbits(mbits * 1.5), "-bufsize", Kbits(mbits * 2),
            // Mit dieser Kennung spielen auch Apple-Geräte und Windows die Datei ab.
            .. h265 ? (string[])["-tag:v", "hvc1"] : [],
        ];
    }

    // Feste Reihenfolge: Denoising steht ganz vorn, vor jedem anderen Arbeitsschritt.
    private static string FirstSteps(VideoStream video, DenoiseFilter? denoise) =>
        (denoise is null ? "" : denoise.Filter + ",") + (video.Interlaced ? "bwdif," : "");

    private static string VideoFilter(Preset preset, VideoStream video, DenoiseFilter? denoise, RawPicture? raw)
    {
        var (w, h) = OutputSize(preset, video);
        // Die Zieldatei hat immer eine konstante Bildrate, auch bei „Wie Original“.
        var fps = $"fps={FrameRates.Target(preset.FrameRate, video)}:start_time=0,";
        // Ganz am Ende und nur die Helligkeit. Ohne festes Format könnte FFmpeg vorher nach RGB und danach mit falscher Matrix zurück wandeln.
        var format = IsTenBit(preset) ? "yuv420p10le" : "yuv420p";
        var end = $",format={format}{(SharpenFilter(preset.Sharpen) is { } sharpen ? $",{sharpen}:planes=1" : "")},setsar=1";
        if (raw is not null)
            return $"{fps}scale={w}:{h}:flags=lanczos+accurate_rnd:out_color_matrix={(ConvertsToBt709(preset, video) ? "bt709" : "bt2020")}:out_range=tv{end}"
                + $",setparams={ColorTags(preset, video)}";
        if (ToneMaps(preset, video))
        {
            // Die Umrechnung ist aufwendig und läuft deshalb auf dem kleineren der beiden Bilder.
            var (scale, map) = ($"scale={w}:{h}:flags=lanczos", ToneMap(video));
            return $"{FirstSteps(video, denoise)}{fps}{((long)w * h < (long)video.Width * video.Height ? $"{scale},{map}" : $"{map},{scale}")}{end}";
        }
        var color = ConvertsToBt709(preset, video) ? $":in_color_matrix={InputMatrix(video)}:out_color_matrix=bt709:out_range=tv" : "";
        return $"{FirstSteps(video, denoise)}{fps}scale={w}:{h}:flags=lanczos{color}{end}";
    }

    private static bool IsTenBit(Preset preset) => preset.Codec == VideoCodec.X265TenBit;
    private static string RawFormat(bool deep) => deep ? "rgb48le" : "rgb24";

    /// <summary>HDR bleibt nur mit 10 Bit erhalten, sonst wird es nach SDR umgerechnet.</summary>
    public static bool KeepsHdr(Preset preset, VideoStream v) => v.IsHdr && IsTenBit(preset);
    private static bool ToneMaps(Preset preset, VideoStream v) => v.IsHdr && !IsTenBit(preset);

    // HDR und SDR mit BT.2020 behalten ihre Farben.
    private static bool ConvertsToBt709(Preset preset, VideoStream v) =>
        ToneMaps(preset, v) || (!v.IsHdr && !v.Matrix.StartsWith("bt2020", StringComparison.Ordinal));

    /// <summary>
    /// HDR nach SDR. 150 Nits werden zu Weiß in SDR. Darunter bleibt das Bild fast unverändert, darüber staucht mobius die Lichter,
    /// statt sie abzuschneiden. In Vergleichen mit bekanntem SDR-Original lag das am nächsten.
    /// </summary>
    private static string ToneMap(VideoStream v)
    {
        const double white = 150;
        var peak = (v.PeakNits / white).ToString("0.##", CultureInfo.InvariantCulture);
        return $"setparams={SourceColors(v)},zscale=t=linear:npl={white:0},format=gbrpf32le,zscale=p=bt709,tonemap=mobius:desat=0:peak={peak},"
            + "zscale=t=bt709:m=bt709:r=tv:d=ordered,format=yuv444p10le,"
            // Die Angaben gelten für das HDR-Bild und wären im neuen falsch.
            + "sidedata=mode=delete:type=MASTERING_DISPLAY_METADATA,sidedata=mode=delete:type=CONTENT_LIGHT_LEVEL";
    }

    // Fehlt eine Angabe, gilt der übliche Wert für HDR.
    private static string SourceColors(VideoStream v)
    {
        static string Or(string value, string usual) => value is "" or "unknown" or "reserved" ? usual : value;
        return $"color_primaries={Or(v.Primaries, "bt2020")}:color_trc={Or(v.Transfer, "bt2020-10")}:colorspace={(v.Matrix == "gbr" ? "gbr" : Or(v.Matrix, "bt2020nc"))}";
    }

    private static string ColorTags(Preset preset, VideoStream v) =>
        ConvertsToBt709(preset, v) ? "color_primaries=bt709:color_trc=bt709:colorspace=bt709" : SourceColors(v with { Matrix = "bt2020nc" });

    // Rohe Bilder tragen keine HDR-Metadaten. mergeplanes nimmt sie vom ersten Bild des Originals und die Farben vom vergrößerten.
    private static string HdrMetadata(Preset preset, VideoStream v)
    {
        var (w, h) = OutputSize(preset, v);
        var rate = FrameRates.Target(preset.FrameRate, v);
        var (n, d) = rate.Split('/') is [var a, var b] ? (a, b) : (rate, "1");
        return $"[1:{v.Index}]trim=end_frame=1,scale={w}:{h},format=yuv420p10le,setsar=1,loop=-1:1,settb={d}/{n},setpts=N[metadata];"
            + $"[picture]settb={d}/{n}[timed];[metadata][timed]mergeplanes=map0s=1:map1s=1:map1p=1:map2s=1:map2p=2:format=yuv420p10le,setparams={ColorTags(preset, v)}[video]";
    }

    private static string InputMatrix(VideoStream v) => v.Matrix switch
    {
        "bt709" => "bt709",
        "smpte170m" or "bt470bg" => "bt601",
        "smpte240m" => "smpte240m",
        "fcc" => "fcc",
        _ when v.IsHdr || v.Matrix.StartsWith("bt2020", StringComparison.Ordinal) => "bt2020",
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
