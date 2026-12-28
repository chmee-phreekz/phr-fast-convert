using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace PhrFastConvert.Core;

public sealed class UsageException(string message) : Exception(message);

/// <summary>Konvertiert Dateien mit einem Preset, das in der App eingestellt wurde.</summary>
/// <param name="output">Bekommt nur die Pfade der neuen Dateien, damit Skripte sie weiterverwenden können.</param>
/// <param name="messages">Bekommt Fortschritt und Fehler.</param>
public sealed class CommandLine(
    PresetStore store, Converter? converter, TextWriter output, TextWriter messages, bool showProgress, string configError = "")
{
    public const int Ok = 0, Failed = 1, WrongUsage = 2, Cancelled = 130;

    private const string Help = """
        Konvertiert Dateien mit einem Preset aus phr-fast-convert.

          phr-fast-convert --preset <Nummer oder Name> <Datei> [<Datei> ...]
          phr-fast-convert --list

          -p, --preset   Preset 1 bis 6 oder sein Name, so wie in der App eingestellt
          -l, --list     zeigt alle Presets
          -h, --help     zeigt diese Hilfe
          --version      zeigt die Version

        Beispiele:
          phr-fast-convert --preset 1 "C:\Videos\Interview.mov"
          phr-fast-convert --preset "FHD small" C:\Videos\*.mov

        Die neue Datei liegt im Ordner des Originals.
        Rückgabewert: 0 = alles fertig, 1 = mindestens eine Datei fehlgeschlagen, 2 = falscher Aufruf, 130 = abgebrochen
        """;

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancel = default)
    {
        try
        {
            string? wanted = null;
            var files = new List<string>();
            var onlyFiles = false;
            for (var i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                if (onlyFiles || !arg.StartsWith('-')) files.AddRange(Expand(arg));
                else if (arg == "--") onlyFiles = true;
                else if (arg is "-h" or "--help") return Print(Help);
                else if (arg == "--version") return Print(Version);
                else if (arg is "-l" or "--list") return ListPresets();
                else if (arg is "-p" or "--preset")
                    wanted = ++i < args.Count ? args[i] : throw new UsageException("Nach --preset fehlt die Nummer oder der Name.");
                else if (arg.StartsWith("--preset=", StringComparison.Ordinal)) wanted = arg["--preset=".Length..];
                else throw new UsageException($"Unbekannte Option: {arg}");
            }
            if (wanted is null) throw new UsageException("Es fehlt das Preset, zum Beispiel --preset 1.");
            if (files.Count == 0) throw new UsageException("Es fehlt die Datei.");
            WarnAboutConfig();
            var slot = FindSlot(wanted);
            return await ConvertAllAsync(slot, files, cancel);
        }
        catch (UsageException e)
        {
            messages.WriteLine(e.Message);
            messages.WriteLine("Hilfe: phr-fast-convert --help");
            return WrongUsage;
        }
        catch (OperationCanceledException)
        {
            messages.WriteLine("Abgebrochen.");
            return Cancelled;
        }
    }

    private async Task<int> ConvertAllAsync(int slot, IReadOnlyList<string> files, CancellationToken cancel)
    {
        if (converter is null)
        {
            messages.WriteLine("FFmpeg fehlt. ffmpeg.exe und ffprobe.exe gehören in den Ordner „ffmpeg“ neben der App.");
            return Failed;
        }
        var preset = store.Load()[slot];
        var failed = false;
        foreach (var file in files)
        {
            var progress = showProgress ? new ProgressLine(messages, Path.GetFileName(file)) : null;
            try
            {
                if (!File.Exists(file)) throw new ConversionException("Datei nicht gefunden");
                var result = await converter.ConvertAsync(file, slot + 1, preset, progress, cancel);
                progress?.Clear();
                output.WriteLine(result);
            }
            catch (Exception e) when (e is ConversionException or IOException or UnauthorizedAccessException)
            {
                progress?.Clear();
                messages.WriteLine($"{file}: {e.Message}");
                failed = true;
            }
            catch (OperationCanceledException)
            {
                progress?.Clear();
                throw;
            }
        }
        return failed ? Failed : Ok;
    }

    private int FindSlot(string wanted)
    {
        var presets = store.Load();
        if (int.TryParse(wanted.TrimStart('p', 'P'), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number >= 1 && number <= presets.Count) return number - 1;

        var matches = Enumerable.Range(0, presets.Count)
            .Where(i => presets[i].DisplayName.Equals(wanted.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new UsageException($"Preset „{wanted}“ gibt es nicht. --list zeigt alle."),
            _ => throw new UsageException($"Mehrere Presets heißen „{wanted}“. Bitte die Nummer angeben."),
        };
    }

    private void WarnAboutConfig()
    {
        if (configError.Length > 0) messages.WriteLine(configError);
    }

    private int ListPresets()
    {
        WarnAboutConfig();
        var presets = store.Load();
        for (var i = 0; i < presets.Count; i++)
            output.WriteLine($"{i + 1}  {presets[i].DisplayName,-24}  {string.Join(" ", presets[i].Summary)}");
        return Ok;
    }

    // Die Windows-Eingabeaufforderung löst *.mov nicht selbst auf.
    private static IEnumerable<string> Expand(string path)
    {
        var name = Path.GetFileName(path);
        if (File.Exists(path) || name.AsSpan().IndexOfAny('*', '?') < 0) return [path];
        var folder = Path.GetDirectoryName(path) is { Length: > 0 } d ? d : ".";
        var found = Directory.Exists(folder) ? Directory.GetFiles(folder, name).Order().ToArray() : [];
        return found.Length > 0 ? found : throw new UsageException($"Keine Datei passt zu {path}");
    }

    private int Print(string text)
    {
        output.WriteLine(text);
        return Ok;
    }

    private static string Version =>
        typeof(CommandLine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    /// <summary>Eine Zeile, die sich selbst überschreibt.</summary>
    private sealed class ProgressLine(TextWriter writer, string file) : IProgress<double>
    {
        private readonly Stopwatch _time = Stopwatch.StartNew();
        private readonly TimeEstimate _estimate = new();
        private string _last = "";
        private int _length;

        public void Report(double value)
        {
            _estimate.Report(value, _time.Elapsed);
            var text = $"{file}: {_estimate.Describe(value, _time.Elapsed)}";
            if (text == _last) return;
            _last = text;
            // Ein kürzerer Text muss den Rest des längeren überschreiben.
            _length = Math.Max(_length, text.Length);
            writer.Write("\r" + text.PadRight(_length));
        }

        public void Clear() => writer.Write("\r" + new string(' ', _length) + "\r");
    }
}
