using System.Globalization;
using System.Text.Json;

namespace PhrFastConvert.Core;

public sealed record VideoStream(
    int Index, int Width, int Height, double PixelAspect, bool Rotated, bool Interlaced,
    string Matrix, string Transfer)
{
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

public sealed record MediaInfo(double DurationSeconds, VideoStream? Video, IReadOnlyList<AudioStream> Audio)
{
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
                    case "video" when video is null && !isStillImage && !IsCoverArt(s):
                        video = ParseVideo(s);
                        break;
                    case "audio" when Text(s, "codec_name") is { Length: > 0 } codec:
                        audio.Add(new(s.GetProperty("index").GetInt32(), codec, (int)Number(Text(s, "sample_rate"))));
                        break;
                }
            }
        }
        return new(duration, video, audio);
    }

    private static VideoStream? ParseVideo(JsonElement s)
    {
        int width = (int)Number(Text(s, "width")), height = (int)Number(Text(s, "height"));
        if (width <= 0 || height <= 0) return null;

        var rotation = 0.0;
        if (s.TryGetProperty("side_data_list", out var sideData))
            foreach (var d in sideData.EnumerateArray())
                if (Text(d, "rotation") is { Length: > 0 } r) rotation = Number(r);

        return new(
            s.GetProperty("index").GetInt32(), width, height,
            ParseRatio(Text(s, "sample_aspect_ratio")),
            Math.Abs(Math.Round(rotation / 90) % 2) == 1,
            Text(s, "field_order") is "tt" or "bb" or "tb" or "bt",
            Text(s, "color_space"), Text(s, "color_transfer"));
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
