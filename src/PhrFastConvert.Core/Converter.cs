using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PhrFastConvert.Core;

public sealed class ConversionException(string message) : Exception(message);

/// <summary>Führt eine Konvertierung aus: Datei lesen, Pegel messen, umwandeln.</summary>
public sealed partial class Converter(string ffmpeg, string ffprobe)
{
    /// <summary>Sucht FFmpeg im Unterordner "ffmpeg", neben der App und im PATH.</summary>
    public static Converter? Locate(string appFolder)
    {
        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        return new[] { Path.Combine(appFolder, "ffmpeg"), appFolder }
            .Concat(path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            .Select(folder => (Ffmpeg: Path.Combine(folder, "ffmpeg" + suffix), Ffprobe: Path.Combine(folder, "ffprobe" + suffix)))
            .Where(tools => File.Exists(tools.Ffmpeg) && File.Exists(tools.Ffprobe))
            .Select(tools => new Converter(tools.Ffmpeg, tools.Ffprobe))
            .FirstOrDefault();
    }

    public async Task<MediaInfo> ProbeAsync(string source, CancellationToken cancel = default)
    {
        var json = new StringBuilder();
        await RunAsync(ffprobe, ["-v", "error", "-of", "json", "-show_format", "-show_streams", "file:" + source],
            line => json.AppendLine(line), null, cancel);
        return MediaInfo.Parse(json.ToString());
    }

    /// <returns>Pfad der neuen Datei.</returns>
    public async Task<string> ConvertAsync(
        string source, int slot, Preset preset, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        source = Path.GetFullPath(source);
        var info = await ProbeAsync(source, cancel);
        var audioOnly = FfmpegArguments.IsAudioOnly(preset, info);
        if (info.Video is null && info.Audio.Count == 0) throw new ConversionException("Keine Video- oder Audiodatei");
        if (audioOnly && info.Audio.Count == 0) throw new ConversionException("Die Datei hat keine Tonspur");

        var peaks = new Dictionary<int, double>();
        foreach (var track in FfmpegArguments.OutputTracks(preset, info))
            if (FfmpegArguments.NeedsEncoding(preset, info, track))
                peaks[track.Index] = await MeasurePeakAsync(source, track, cancel);

        var destination = OutputFile.For(source, slot, audioOnly, DateTime.Now);
        // Erst nach erfolgreichem Ende bekommt die Datei ihren richtigen Namen.
        var partial = destination + ".part";
        try
        {
            await RunAsync(ffmpeg, FfmpegArguments.Convert(source, partial, preset, info, peaks), line =>
            {
                if (info.DurationSeconds > 0 && line.StartsWith("out_time_us=", StringComparison.Ordinal)
                    && long.TryParse(line.AsSpan(12), CultureInfo.InvariantCulture, out var us))
                    progress?.Report(Math.Clamp(us / 1e6 / info.DurationSeconds, 0, 1));
            }, null, cancel);
            File.Move(partial, destination);
            return destination;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    public async Task<double> MeasurePeakAsync(string source, AudioStream track, CancellationToken cancel = default)
    {
        var peak = double.NegativeInfinity;
        await RunAsync(ffmpeg, FfmpegArguments.MeasurePeak(source, track), null, line =>
        {
            if (PeakLine().Match(line) is { Success: true } m
                && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var db))
                peak = db;
        }, cancel);
        return peak;
    }

    private static async Task RunAsync(
        string program, IReadOnlyList<string> args, Action<string>? onOutput, Action<string>? onError, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);

        using var process = Process.Start(start) ?? throw new ConversionException("FFmpeg lässt sich nicht starten");
        using var kill = cancel.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { /* schon beendet */ }
        });

        var lastError = "";
        await Task.WhenAll(
            ReadLinesAsync(process.StandardOutput, onOutput),
            ReadLinesAsync(process.StandardError, line =>
            {
                if (!string.IsNullOrWhiteSpace(line)) lastError = line.Trim();
                onError?.Invoke(line);
            }));
        await process.WaitForExitAsync(CancellationToken.None);

        cancel.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new ConversionException(lastError.Length > 0 ? lastError : $"FFmpeg endete mit Code {process.ExitCode}");
    }

    private static async Task ReadLinesAsync(StreamReader reader, Action<string>? onLine)
    {
        while (await reader.ReadLineAsync() is { } line) onLine?.Invoke(line);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    [GeneratedRegex(@"Peak level dB:\s*(-?[\d.]+|-inf)")]
    private static partial Regex PeakLine();
}
