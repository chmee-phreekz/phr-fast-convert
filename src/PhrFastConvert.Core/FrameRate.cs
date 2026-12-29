using System.Globalization;

namespace PhrFastConvert.Core;

public enum FrameRate { Original, Fps23976, Fps24, Fps25, Fps2997, Fps30, Fps50, Fps5994, Fps60 }

/// <summary>Bildraten als exakte Brüche, wie FFmpeg sie erwartet.</summary>
public static class FrameRates
{
    private static readonly Dictionary<FrameRate, (string Name, string Fraction)> Fixed = new()
    {
        [FrameRate.Fps23976] = ("23,976", "24000/1001"),
        [FrameRate.Fps24] = ("24", "24/1"),
        [FrameRate.Fps25] = ("25", "25/1"),
        [FrameRate.Fps2997] = ("29,97", "30000/1001"),
        [FrameRate.Fps30] = ("30", "30/1"),
        [FrameRate.Fps50] = ("50", "50/1"),
        [FrameRate.Fps5994] = ("59,94", "60000/1001"),
        [FrameRate.Fps60] = ("60", "60/1"),
    };

    public static string Name(FrameRate rate) => Fixed.TryGetValue(rate, out var f) ? f.Name : "Wie Original";

    /// <summary>Bildrate als Zahl für die Anzeige, zum Beispiel „29,97“.</summary>
    public static string Text(string fraction) => Value(fraction).ToString("0.###", CultureInfo.GetCultureInfo("de-DE"));

    /// <summary>Konstante Bildrate der Zieldatei.</summary>
    public static string Target(FrameRate rate, VideoStream video) => Fixed.TryGetValue(rate, out var f) ? f.Fraction : video.FrameRate;

    /// <summary>Rundet eine gemessene Durchschnittsrate auf die nächste übliche Bildrate, wenn sie höchstens 2 % daneben liegt.</summary>
    public static string Snap(string average)
    {
        var value = Value(average);
        var nearest = Fixed.Values.Select(f => f.Fraction).MinBy(f => Math.Abs(Value(f) - value))!;
        return Math.Abs(Value(nearest) / value - 1) <= 0.02 ? nearest : average;
    }

    public static double Value(string fraction) =>
        fraction.Split('/') is [var n, var d]
        && double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
        && double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && b > 0 ? a / b : 0;
}
