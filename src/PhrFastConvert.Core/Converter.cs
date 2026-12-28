using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PhrFastConvert.Core;

public sealed class ConversionException(string message) : Exception(message);

/// <summary>Führt eine Konvertierung aus: Datei lesen, Pegel messen, umwandeln.</summary>
public sealed partial class Converter(string ffmpeg, string ffprobe)
{
    private bool? _denoiseOnGpu;

    /// <summary>Für Tests: Superscaling notfalls sehr langsam auf der CPU rechnen.</summary>
    public bool AllowSuperscalingOnCpu { get; init; }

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
            void OnProgress(string line)
            {
                if (info.DurationSeconds > 0 && line.StartsWith("out_time_us=", StringComparison.Ordinal)
                    && long.TryParse(line.AsSpan(12), CultureInfo.InvariantCulture, out var us))
                    progress?.Report(Math.Clamp(us / 1e6 / info.DurationSeconds, 0, 1));
            }

            var denoise = audioOnly ? null : await DenoiseFilterAsync(preset, info.Video!, cancel);
            if (!audioOnly && preset.Superscale && Superscaler.ScaleFor(preset.Video!, info.Video!) is { } scale)
            {
                var (w, h) = info.Video!.DisplaySize;
                var raw = new RawPicture(w * scale, h * scale, FfmpegArguments.SuperscaleRate(preset, info.Video));
                await SuperscaleAsync(scale, w, h, FfmpegArguments.DecodeRaw(source, info.Video, denoise, raw.FrameRate),
                    FfmpegArguments.Convert(source, partial, preset, info, peaks, raw: raw), OnProgress, cancel);
            }
            else
                await RunAsync(ffmpeg, FfmpegArguments.Convert(source, partial, preset, info, peaks, denoise), OnProgress, null, cancel);
            File.Move(partial, destination);
            return destination;
        }
        catch
        {
            await TryDeleteAsync(partial);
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

    private async Task<DenoiseFilter?> DenoiseFilterAsync(Preset preset, VideoStream video, CancellationToken cancel)
    {
        if (preset.Denoise == Denoise.Off) return null;
        _denoiseOnGpu ??= await DenoiseFilter.GpuWorksAsync(ffmpeg, cancel);
        return DenoiseFilter.For(preset.Denoise, video, _denoiseOnGpu.Value);
    }

    /// <summary>Ein FFmpeg liest und entrauscht, das Netz vergrößert, ein zweites FFmpeg schreibt die Zieldatei.</summary>
    private async Task SuperscaleAsync(
        int scale, int width, int height, IReadOnlyList<string> decode, IReadOnlyList<string> encode,
        Action<string> onProgress, CancellationToken cancel)
    {
        using var scaler = await Task.Run(() => new Superscaler(scale, AllowSuperscalingOnCpu), cancel);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        // Beide Prozesse geben ihre Datenströme hierher ab und laufen, bis das letzte Bild durch ist.
        var decoded = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        var encoder = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pumped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task Pump()
        {
            try
            {
                var frames = await scaler.PumpAsync(
                    await decoded.Task.WaitAsync(stop.Token), await encoder.Task.WaitAsync(stop.Token), width, height, stop.Token);
                if (frames == 0) throw new ConversionException("Das Video enthält keine lesbaren Bilder");
            }
            finally { pumped.TrySetResult(); }
        }

        async Task StopOthersOnError(Task step)
        {
            try { await step; }
            catch { stop.Cancel(); throw; }
        }

        var steps = new[]
        {
            StopOthersOnError(RunAsync(ffmpeg, decode, null, null, stop.Token, output: s => { decoded.SetResult(s); return pumped.Task; })),
            StopOthersOnError(RunAsync(ffmpeg, encode, onProgress, null, stop.Token, input: encoder.SetResult)),
            StopOthersOnError(Pump()),
        };
        try { await Task.WhenAll(steps); }
        catch (Exception)
        {
            cancel.ThrowIfCancellationRequested();
            var errors = steps.Select(s => s.Exception?.InnerException).Where(e => e is not null).ToArray();
            // Die Meldung von FFmpeg erklärt mehr als die abgerissene Leitung dahinter.
            throw errors.FirstOrDefault(e => e is ConversionException) ?? new ConversionException(
                "Superscaling fehlgeschlagen: " + (errors.FirstOrDefault()?.Message ?? "unbekannter Fehler"));
        }
    }

    /// <param name="input">Bekommt die Standardeingabe für rohe Daten und muss sie schließen.</param>
    /// <param name="output">Bekommt die Standardausgabe für rohe Daten statt <paramref name="onOutput"/>.</param>
    private static async Task RunAsync(
        string program, IReadOnlyList<string> args, Action<string>? onOutput, Action<string>? onError, CancellationToken cancel,
        Action<Stream>? input = null, Func<Stream, Task>? output = null)
    {
        cancel.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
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

        input?.Invoke(process.StandardInput.BaseStream);
        var lastError = "";
        await Task.WhenAll(
            output?.Invoke(process.StandardOutput.BaseStream) ?? ReadLinesAsync(process.StandardOutput, onOutput),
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

    // Windows gibt die Datei nach dem Beenden von FFmpeg manchmal erst etwas später frei.
    private static async Task TryDeleteAsync(string path)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(100); }
        }
    }

    [GeneratedRegex(@"Peak level dB:\s*(-?[\d.]+|-inf)")]
    private static partial Regex PeakLine();
}
