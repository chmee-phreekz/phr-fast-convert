using System.Globalization;

namespace PhrFastConvert.Core;

public static class FileSize
{
    /// <summary>Zum Beispiel „1.4 GB“. Wie im Explorer zählt 1 KB als 1024 Byte.</summary>
    public static string Text(long bytes)
    {
        string[] units = ["KB", "MB", "GB", "TB"];
        var size = bytes / 1024.0;
        var unit = 0;
        while (Math.Round(size) >= 1000 && unit < units.Length - 1) { size /= 1024; unit++; }
        return size.ToString(size < 10 && unit > 0 ? "0.#" : "0", CultureInfo.InvariantCulture) + " " + units[unit];
    }
}
