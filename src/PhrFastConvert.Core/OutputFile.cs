using System.Globalization;

namespace PhrFastConvert.Core;

public static class OutputFile
{
    /// <summary>Gleicher Ordner, gleicher Name, dahinter _P1_JJJJMMTTHHMM. Vorhandene Dateien werden nie überschrieben.</summary>
    public static string For(string source, int slot, bool audioOnly, DateTime now, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        var stamp = now.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        var stem = Path.Combine(Path.GetDirectoryName(source) ?? "",
            $"{Path.GetFileNameWithoutExtension(source)}_P{slot}_{stamp}");
        var extension = audioOnly ? ".mp3" : ".mp4";

        var candidate = stem + extension;
        for (var n = 2; exists(candidate); n++) candidate = $"{stem}_{n}{extension}";
        return candidate;
    }
}
