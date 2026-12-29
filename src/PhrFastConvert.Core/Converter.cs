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

    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".tif", ".tiff", ".webp", ".bmp", ".gif", ".tga", ".jp2", ".jxl", ".psd", ".exr" };

    public async Task<MediaInfo> ProbeAsync(string source, CancellationToken cancel = default)
    {
        var json = new StringBuilder();
        await RunAsync(ffprobe, ["-v", "error", "-of", "json", "-show_format", "-show_streams", "file:" + source],
            line => json.AppendLine(line), null, cancel);
        var info = MediaInfo.Parse(json.ToString());
        var isGif = Path.GetExtension(source).Equals(".gif", StringComparison.OrdinalIgnoreCase);
        if (info.Video is { RateIsDoubtful: true } && !info.IsImage && !isGif)
        {
            // Zeitstempel der ersten Minute, ohne ein Bild zu dekodieren. Das dauert nur einen Augenblick.
            var times = new List<string>();
            await RunAsync(ffprobe, ["-v", "error", "-of", "csv=p=0", "-select_streams", $"{info.Video.Index}",
                "-show_entries", "packet=pts_time", "-read_intervals", "%+60", "file:" + source], times.Add, null, cancel);
            return info.WithMeasuredRate(times);
        }
        if (info.Video is null || !(info.IsImage || isGif)) return info;

        json.Clear();
        await RunAsync(ffprobe, ["-v", "error", "-of", "json", "-select_streams", $"{info.Video.Index}", "-show_frames", "-read_intervals", "%+#2", "file:" + source],
            line => json.AppendLine(line), null, cancel);
        return info.WithFrames(json.ToString());
    }

    /// <returns>Pfad der neuen Datei.</returns>
    public async Task<string> ConvertAsync(
        string source, int slot, Preset preset, IProgress<double>? progress = null, CancellationToken cancel = default,
        StageMeter? meter = null, Action<MediaInfo>? onInfo = null)
    {
        source = Path.GetFullPath(source);
        // FFmpeg liest hier nur eine Kachel oder verliert die Transparenz. Lieber absagen als ein falsches Bild liefern.
        if (Path.GetExtension(source).ToLowerInvariant() is ".heic" or ".heif" or ".avif")
            throw new ConversionException("HEIC und AVIF werden noch nicht unterstützt");
        // In Bildnamen hält FFmpeg diese Zeichen für Platzhalter einer Bildfolge.
        if (Path.GetFullPath(source).IndexOfAny(['%', '*', '?', '{', '[']) >= 0 && ImageExtensions.Contains(Path.GetExtension(source)))
        {
            var copy = Path.Combine(Path.GetTempPath(), $"phr-{Guid.NewGuid():N}{Path.GetExtension(source)}");
            File.Copy(source, copy);
            try { return await ConvertAsync(copy, source, slot, preset, progress, cancel, meter, onInfo); }
            finally { await TryDeleteAsync(copy); }
        }
        return await ConvertAsync(source, source, slot, preset, progress, cancel, meter, onInfo);
    }

    /// <param name="original">Bestimmt Name und Ordner der neuen Datei.</param>
    private async Task<string> ConvertAsync(
        string source, string original, int slot, Preset preset, IProgress<double>? progress, CancellationToken cancel,
        StageMeter? meter, Action<MediaInfo>? onInfo)
    {
        var info = await ProbeAsync(source, cancel);
        onInfo?.Invoke(info);
        if (info.Video is not null && preset.SizeIsMissing)
            throw new ConversionException($"Die Größe „{preset.Target}“ steht nicht in {SizeConfig.FileName}. Bitte im Preset eine andere wählen.");
        if (info is { IsImage: true, Video: not null })
            return await ConvertImageAsync(source, OutputFile.For(original, slot, ".png", DateTime.Now), preset, info.Video, cancel);
        var audioOnly = FfmpegArguments.IsAudioOnly(preset, info);
        if (info.Video is null && info.Audio.Count == 0) throw new ConversionException("Keine Video-, Audio- oder Bilddatei");
        if (audioOnly && info.Audio.Count == 0) throw new ConversionException("Die Datei hat keine Tonspur");

        var peaks = new Dictionary<int, double>();
        foreach (var track in FfmpegArguments.OutputTracks(preset, info))
            if (FfmpegArguments.NeedsEncoding(preset, info, track))
                peaks[track.Index] = await MeasurePeakAsync(source, track, cancel);

        var destination = OutputFile.For(original, slot, FfmpegArguments.Extension(preset, info), DateTime.Now);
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
            if (!audioOnly && Superscaler.ScaleFor(preset, info.Video!) is { } scale)
            {
                var (w, h) = info.Video!.DisplaySize;
                var raw = new RawPicture(w * scale, h * scale, FfmpegArguments.SuperscaleRate(preset, info.Video));
                await SuperscaleAsync(scale, w, h, FfmpegArguments.DecodeRaw(source, info.Video, denoise, raw.FrameRate),
                    FfmpegArguments.Convert(source, partial, preset, info, peaks, raw: raw), OnProgress, meter, cancel);
            }
            else
                await RunAsync(ffmpeg, FfmpegArguments.Convert(source, partial, preset, info, peaks, denoise), OnProgress, Bench(meter), cancel, watch: p => meter?.Watch(p, StageMeter.Role.Both));
            File.Move(partial, destination);
            return destination;
        }
        catch
        {
            await TryDeleteAsync(partial);
            throw;
        }
    }

    /// <summary>Einzelbild nach denselben Größenregeln wie Video, immer als PNG. Denoising gibt es hier nie.</summary>
    private async Task<string> ConvertImageAsync(string source, string destination, Preset preset, VideoStream picture, CancellationToken cancel)
    {
        if (preset.IsAudioOnly) throw new ConversionException("Dieses Preset gibt nur Ton aus. Bilder brauchen ein Preset mit einer Größe.");
        var (width, height) = picture.Rotated ? (picture.Height, picture.Width) : (picture.Width, picture.Height);
        if ((long)width * height * 8 > Array.MaxLength) throw new ConversionException("Das Bild ist zu groß");

        var deep = StillImage.IsDeep(picture.PixelFormat);
        var image = new RawImage(width, height, deep, await ReadAllAsync(FfmpegArguments.DecodeImage(source, deep), cancel));
        if (image.Data.Length != width * height * (deep ? 8 : 4)) throw new ConversionException("Das Bild lässt sich nicht lesen");
        var transparent = image.HasTransparency;
        var profile = StillImage.ColorProfileChunk(await ReadAllAsync(FfmpegArguments.ExtractProfile(source), cancel));

        var (w, h) = FfmpegArguments.OutputSize(preset, picture, image: true);
        var result = await Task.Run(() =>
        {
            if (Superscaler.ScaleFor(preset, picture) is { } scale)
            {
                using var scaler = new Superscaler(scale, AllowSuperscalingOnCpu);
                var (color, alpha) = StillImage.Split(image);
                image = StillImage.Join(scaler.Enlarge(color, width, height), transparent ? scaler.Enlarge(alpha, width, height) : null,
                    width * scale, height * scale);
            }
            var resized = StillImage.Resize(image, w, h, cancel);
            return transparent && preset.Sharpen != Sharpen.Off ? StillImage.ColorHiddenEdges(resized) : resized;
        }, cancel);

        var png = await ReadAllAsync(FfmpegArguments.EncodePng(result, transparent, preset.Sharpen), cancel, result.Data);
        var partial = destination + ".part";
        try
        {
            await using (var file = File.Create(partial))
            {
                await file.WriteAsync(png.AsMemory(0, StillImage.AfterHeader), cancel);
                await file.WriteAsync(profile, cancel);
                await file.WriteAsync(png.AsMemory(StillImage.AfterHeader), cancel);
            }
            File.Move(partial, destination);
            return destination;
        }
        catch
        {
            await TryDeleteAsync(partial);
            throw;
        }
    }

    /// <summary>Lässt FFmpeg laufen und gibt seine Standardausgabe zurück.</summary>
    private async Task<byte[]> ReadAllAsync(IReadOnlyList<string> args, CancellationToken cancel, byte[]? input = null)
    {
        var output = new MemoryStream();
        var writing = Task.CompletedTask;
        await RunAsync(ffmpeg, args, null, null, cancel,
            input: input is null ? null : stream => writing = WriteAsync(stream, input),
            output: stream => stream.CopyToAsync(output));
        await writing;
        return output.ToArray();

        static async Task WriteAsync(Stream stream, byte[] data)
        {
            try { await using (stream) await stream.WriteAsync(data); }
            catch (IOException) { /* FFmpeg hat vorzeitig aufgehört, seine Meldung folgt über den Rückgabewert */ }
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

    // Zeit des Denoisings auf der Grafikkarte. In der Rechenzeit der CPU taucht sie nicht auf.
    private static Action<string>? Bench(StageMeter? meter) =>
        meter is null ? null : line => { if (StageMeter.BenchSeconds(line) is { } seconds) meter.AddGpu(seconds); };

    /// <summary>Ein FFmpeg liest und entrauscht, das Netz vergrößert, ein zweites FFmpeg schreibt die Zieldatei.</summary>
    private async Task SuperscaleAsync(
        int scale, int width, int height, IReadOnlyList<string> decode, IReadOnlyList<string> encode,
        Action<string> onProgress, StageMeter? meter, CancellationToken cancel)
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
                    await decoded.Task.WaitAsync(stop.Token), await encoder.Task.WaitAsync(stop.Token), width, height, stop.Token, meter);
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
            StopOthersOnError(RunAsync(ffmpeg, decode, null, Bench(meter), stop.Token, output: s => { decoded.SetResult(s); return pumped.Task; },
                watch: p => meter?.Watch(p, StageMeter.Role.Decoder))),
            StopOthersOnError(RunAsync(ffmpeg, encode, onProgress, null, stop.Token, input: encoder.SetResult, watch: p => meter?.Watch(p, StageMeter.Role.Encoder))),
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
        Action<Stream>? input = null, Func<Stream, Task>? output = null, Func<Process, IDisposable?>? watch = null)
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

        using var watching = watch?.Invoke(process);
        input?.Invoke(process.StandardInput.BaseStream);
        var lastError = "";
        await Task.WhenAll(
            output?.Invoke(process.StandardOutput.BaseStream) ?? ReadLinesAsync(process.StandardOutput, onOutput),
            ReadLinesAsync(process.StandardError, line =>
            {
                if (!string.IsNullOrWhiteSpace(line) && !line.Contains("[info]", StringComparison.Ordinal)) lastError = line.Replace("[error] ", "").Trim();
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
