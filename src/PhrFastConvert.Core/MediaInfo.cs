using System.Globalization;
using System.Text.Json;

namespace PhrFastConvert.Core;

public sealed record VideoStream(
    int Index, int Width, int Height, double PixelAspect, bool Rotated, bool Interlaced,
    string Matrix, string Transfer, bool TopFieldFirst = true, string FrameRate = "25/1", string PixelFormat = "")
{
    /// <summary>Die Angabe der Datei ist nicht vertrauenswürdig, die Bildrate muss an den Bildern selbst gemessen werden.</summary>
    public bool RateIsDoubtful { get; init; }
    public string Codec { get; init; } = "";
    public string Primaries { get; init; } = "";
    public bool IsHdr => Transfer is "smpte2084" or "arib-std-b67";
    /// <summary>Hellster Wert in Nits laut Metadaten, sonst der übliche Wert 1000.</summary>
    public double PeakNits { get; init; } = 1000;
    /// <summary>Dolby Vision Profil 5. Die Farben stimmen dort nur mit den Dolby-Daten, die FFmpeg nicht anwendet.</summary>
    public bool NeedsDolbyVision { get; init; }

    /// <summary>Größe in quadratischen Pixeln, Drehung eingerechnet.</summary>
    public (int Width, int Height) DisplaySize
    {
        get
        {
            var width = Math.Max(1, (int)Math.Round(Width * PixelAspect));
            return Rotated ? (Height, width) : (width, Height);
        }
    }

    /// <summary>Seitenverhältnis, wie es angezeigt wird (Pixelformat und Drehung eingerechnet).</summary>
    public double DisplayAspect
    {
        get
        {
            var aspect = Width * PixelAspect / Height;
            return Rotated ? 1 / aspect : aspect;
        }
    }
}

public sealed record AudioStream(int Index, string Codec, int SampleRate);

public sealed record MediaInfo(double DurationSeconds, VideoStream? Video, IReadOnlyList<AudioStream> Audio, bool IsImage = false)
{
    /// <summary>
    /// Ergänzt Einzelbilder um Angaben, die erst im Bild selbst stehen: die Drehung (Fotos vom Handy) und bei GIF,
    /// ob es überhaupt ein Einzelbild ist.
    /// </summary>
    /// <param name="framesJson">Ausgabe von ffprobe -show_frames.</param>
    public MediaInfo WithFrames(string framesJson)
    {
        using var doc = JsonDocument.Parse(framesJson);
        if (Video is null || !doc.RootElement.TryGetProperty("frames", out var frames) || frames.GetArrayLength() == 0) return this;
        return this with { Video = Video with { Rotated = IsRotated(frames[0]) }, IsImage = frames.GetArrayLength() == 1 };
    }

    /// <summary>Liest die JSON-Ausgabe von ffprobe (-show_format -show_streams).</summary>
    public static MediaInfo Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var format = root.TryGetProperty("format", out var f) ? f : default;
        var formatName = Text(format, "format_name");
        var isStillImage = formatName == "image2" || formatName.EndsWith("_pipe", StringComparison.Ordinal);

        VideoStream? video = null;
        var audio = new List<AudioStream>();
        var duration = Number(Text(format, "duration"));

        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                duration = Math.Max(duration, Number(Text(s, "duration")));
                switch (Text(s, "codec_type"))
                {
                    case "video" when video is null && !IsCoverArt(s):
                        video = ParseVideo(s, formatName == "flv");
                        break;
                    case "audio" when Text(s, "codec_name") is { Length: > 0 } codec:
                        audio.Add(new(s.GetProperty("index").GetInt32(), codec, (int)Number(Text(s, "sample_rate"))));
                        break;
                }
            }
        }
        return new(duration, video, audio, isStillImage);
    }

    private static VideoStream? ParseVideo(JsonElement s, bool isFlv)
    {
        int width = (int)Number(Text(s, "width")), height = (int)Number(Text(s, "height"));
        if (width <= 0 || height <= 0) return null;

        string exact = Text(s, "r_frame_rate"), average = Text(s, "avg_frame_rate");
        var rate = PickRate(exact, average);
        return new(
            s.GetProperty("index").GetInt32(), width, height,
            ParseRatio(Text(s, "sample_aspect_ratio")),
            IsRotated(s),
            Text(s, "field_order") is "tt" or "bb" or "tb" or "bt",
            Text(s, "color_space"), Text(s, "color_transfer"),
            Text(s, "field_order") is not ("bb" or "tb"),
            rate,
            Text(s, "pix_fmt"))
        {
            Codec = Text(s, "codec_name"),
            Primaries = Text(s, "color_primaries"),
            NeedsDolbyVision = SideData(s).Any(d => Text(d, "dv_profile") == "5"),
            // FLV übernimmt den Durchschnitt ungeprüft aus den Metadaten, dort stehen auch Werte wie 1000.
            RateIsDoubtful = FrameRates.Value(rate) > 61 || (isFlv && FrameRates.Value(average) > 0 && rate != exact),
        };
    }

    /// <summary>Ersetzt eine unglaubwürdige Bildrate durch die gemessene.</summary>
    /// <param name="times">Zeitstempel der ersten Bilder in Sekunden, eine Zahl pro Zeile.</param>
    public MediaInfo WithMeasuredRate(IEnumerable<string> times)
    {
        if (Video is null) return this;
        var seconds = times.Select(t => double.TryParse(t.Trim().TrimEnd(','), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : double.NaN)
            .Where(double.IsFinite).ToArray();
        var span = seconds.Length < 2 ? 0 : seconds.Max() - seconds.Min();
        var rate = span > 0
            ? FrameRates.Snap(string.Create(CultureInfo.InvariantCulture, $"{(seconds.Length - 1) * 1000L}/{Math.Max(1, Math.Round(span * 1000))}"))
            : FrameRates.Value(Video.FrameRate) is >= 1 and <= 240 ? Video.FrameRate : "25/1";
        // Stimmt die Angabe der Datei doch, etwa bei echten 120 fps, ist sie genauer als die Messung.
        if (Math.Abs(FrameRates.Value(rate) / FrameRates.Value(Video.FrameRate) - 1) < 0.02) rate = Video.FrameRate;
        return this with { Video = Video with { FrameRate = rate, RateIsDoubtful = false } };
    }

    /// <summary>Ergänzt bei HDR die Helligkeit aus den Metadaten des ersten Bildes.</summary>
    /// <param name="framesJson">Ausgabe von ffprobe -show_frames.</param>
    public MediaInfo WithPeak(string framesJson)
    {
        using var doc = JsonDocument.Parse(framesJson);
        if (Video is null || !doc.RootElement.TryGetProperty("frames", out var frames) || frames.GetArrayLength() == 0) return this;
        double content = 0, display = 0;
        foreach (var d in SideData(frames[0]))
        {
            content = Math.Max(content, Number(Text(d, "max_content")));
            var parts = Text(d, "max_luminance").Split('/');
            if (parts.Length == 2 && Number(parts[1]) > 0) display = Number(parts[0]) / Number(parts[1]);
        }
        var peak = content > 0 ? content : display;
        // Manche Dateien nennen unsinnige Werte. Unter 300 Nits gäbe es kaum etwas umzurechnen.
        return peak > 0 ? this with { Video = Video with { PeakNits = Math.Clamp(peak, 300, 10000) } } : this;
    }

    private static IEnumerable<JsonElement> SideData(JsonElement e) =>
        e.TryGetProperty("side_data_list", out var list) ? list.EnumerateArray() : [];

    private static bool IsRotated(JsonElement e)
    {
        var rotation = 0.0;
        foreach (var d in SideData(e))
            if (Text(d, "rotation") is { Length: > 0 } r) rotation = Number(r);
        return Math.Abs(Math.Round(rotation / 90) % 2) == 1;
    }

    // r_frame_rate ist bei normalen Dateien exakt, bei variabler Bildrate aber oft unsinnig hoch. Dann zählt der Durchschnitt.
    private static string PickRate(string exact, string average)
    {
        double e = FrameRates.Value(exact), a = FrameRates.Value(average);
        if (e <= 0 && a <= 0) return "25/1";
        return a <= 0 || (e > 0 && Math.Abs(e / a - 1) < 0.01) ? exact : FrameRates.Snap(average);
    }

    private static bool IsCoverArt(JsonElement s) =>
        s.TryGetProperty("disposition", out var d) && Text(d, "attached_pic") == "1";

    private static double ParseRatio(string text)
    {
        var parts = text.Split(':');
        if (parts.Length != 2) return 1;
        double a = Number(parts[0]), b = Number(parts[1]);
        return a > 0 && b > 0 ? a / b : 1;
    }

    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ToString() : "";

    private static double Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : 0;
}
