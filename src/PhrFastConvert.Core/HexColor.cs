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

    /// <summary>Mischt Weiß bei, 0 lässt die Farbe unverändert, 1 ergibt Weiß.</summary>
    public static string Lighten(string hex, double amount)
    {
        var (r, g, b) = ToRgb(hex);
        byte Mix(byte c) => (byte)Math.Round(c + (255 - c) * amount);
        return $"#{Mix(r):X2}{Mix(g):X2}{Mix(b):X2}";
    }

    /// <summary>Wählt Schwarz oder Weiß, je nachdem, was auf der Farbe besser lesbar ist.</summary>
    public static string TextOn(string hex)
    {
        static double Linear(byte c) => c / 255.0 <= 0.04045 ? c / 255.0 / 12.92 : Math.Pow((c / 255.0 + 0.055) / 1.055, 2.4);
        var (r, g, b) = ToRgb(hex);
        var luminance = 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
        return luminance > 0.179 ? "#000000" : "#FFFFFF";
    }
}
