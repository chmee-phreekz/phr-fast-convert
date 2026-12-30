using System.Globalization;

namespace PhrFastConvert.Core;

public static class HexColor
{
    /// <summary>Versteht #RRGGBB, RRGGBB, #RGB und RGB, auch mit Leerzeichen drumherum. Ergebnis ist immer #RRGGBB.</summary>
    public static bool TryNormalize(string? text, out string hex)
    {
        hex = "";
        var digits = (text ?? "").Trim().TrimStart('#');
        if (digits.Length == 3) digits = string.Concat(digits.Select(c => new string(c, 2)));
        if (digits.Length != 6 || !digits.All(char.IsAsciiHexDigit)) return false;
        hex = "#" + digits.ToUpperInvariant();
        return true;
    }

    public static (byte R, byte G, byte B) ToRgb(string hex)
    {
        var value = int.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return ((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }

    /// <summary>Mischt <paramref name="other"/> bei, 0 lässt die Farbe unverändert.</summary>
    public static string Mix(string hex, string other, double amount)
    {
        var (a, b) = (ToRgb(hex), ToRgb(other));
        byte Part(byte x, byte y) => (byte)Math.Round(x + (y - x) * amount);
        return $"#{Part(a.R, b.R):X2}{Part(a.G, b.G):X2}{Part(a.B, b.B):X2}";
    }

    /// <summary>Farbe für große Schrift: Weiß, solange der Kontrast dafür reicht (3:1), sonst Schwarz.</summary>
    public static string TextOn(string hex) => Luminance(hex) > 0.3 ? "#000000" : "#FFFFFF";

    /// <summary>Dunkelt die Farbe ab, bis auch kleine weiße Schrift darauf lesbar ist (4,5:1).</summary>
    public static string UnderWhiteText(string hex)
    {
        var result = hex;
        for (var amount = 0.05; Luminance(result) > 0.183; amount += 0.05) result = Mix(hex, "#000000", amount);
        return result;
    }

    /// <summary>Ob sich zwei Farben nebeneinander kaum unterscheiden.</summary>
    public static bool IsClose(string first, string second)
    {
        var (a, b) = (ToRgb(first), ToRgb(second));
        return Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 60;
    }

    private static double Luminance(string hex)
    {
        static double Linear(byte c) => c / 255.0 <= 0.04045 ? c / 255.0 / 12.92 : Math.Pow((c / 255.0 + 0.055) / 1.055, 2.4);
        var (r, g, b) = ToRgb(hex);
        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    }
}
