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
        Converts files with a preset from phr-fast-convert.

          phr-fast-convert --preset <number or name> <file> [<file> ...]
          phr-fast-convert --list

          -p, --preset   preset 1 to 6 or its name, as set up in the app
          -l, --list     lists all presets
          -h, --help     shows this help
          --version      shows the version
          --             everything after this is a file, even if it starts with "-"

        Examples:
          phr-fast-convert --preset 1 "C:\Videos\Interview.mov"
          phr-fast-convert --preset "FHD small" C:\Videos\*.mov

        The new file is saved in the folder of the original.
        Exit code: 0 = all done, 1 = at least one file failed, 2 = wrong usage, 130 = cancelled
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
                    wanted = ++i < args.Count ? args[i] : throw new UsageException("--preset needs a number or a name.");
                else if (arg.StartsWith("--preset=", StringComparison.Ordinal)) wanted = arg["--preset=".Length..];
                else throw new UsageException($"Unknown option: {arg}");
            }
            if (wanted is null) throw new UsageException("The preset is missing, for example --preset 1.");
            if (files.Count == 0) throw new UsageException("The file is missing.");
            WarnAboutConfig();
            var slot = FindSlot(wanted);
            return await ConvertAllAsync(slot, files, cancel);
        }
        catch (UsageException e)
        {
            messages.WriteLine(e.Message);
            messages.WriteLine("Help: phr-fast-convert --help");
            return WrongUsage;
        }
        catch (OperationCanceledException)
        {
            messages.WriteLine("Cancelled.");
            return Cancelled;
        }
    }

    private async Task<int> ConvertAllAsync(int slot, IReadOnlyList<string> files, CancellationToken cancel)
    {
        if (converter is null)
        {
            messages.WriteLine("FFmpeg is missing. ffmpeg.exe and ffprobe.exe belong in the folder “ffmpeg” next to the app.");
            return Failed;
        }
        var preset = store.Load()[slot];
        var failed = false;
        foreach (var file in files)
        {
            var progress = showProgress ? new ProgressLine(messages, Path.GetFileName(file)) : null;
            try
            {
                if (!File.Exists(file)) throw new ConversionException("File not found");
                var result = await converter.ConvertAsync(file, slot + 1, preset, progress, cancel, onEncoder: name =>
                {
                    if (name != Converter.CpuFallback) return;
                    progress?.Clear();
                    messages.WriteLine($"{Path.GetFileName(file)}: No suitable GPU encoder found, using the CPU.");
                }, onSlowSuperscale: () =>
                {
                    progress?.Clear();
                    messages.WriteLine($"{Path.GetFileName(file)}: {Converter.SlowSuperscale}");
                });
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
            0 => throw new UsageException($"There is no preset “{wanted}”. --list shows all of them."),
            _ => throw new UsageException($"Several presets are called “{wanted}”. Please use the number."),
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
        return found.Length > 0 ? found : throw new UsageException($"No file matches {path}");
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
