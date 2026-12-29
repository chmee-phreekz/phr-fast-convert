using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.ML.OnnxRuntime;

namespace PhrFastConvert.Core;

/// <summary>Bilder, die als rohes RGB aus der Vergrößerung kommen.</summary>
public sealed record RawPicture(int Width, int Height, string FrameRate);

/// <summary>Vergrößert Bilder mit Real-ESRGAN (realesr-general-x4v3) um den Faktor 2 oder 4.</summary>
public sealed class Superscaler : IDisposable
{
    private readonly InferenceSession _session;
    private readonly int _scale;

    /// <param name="allowCpu">Für Tests. Auf der CPU dauert ein FullHD-Bild viele Sekunden.</param>
    public Superscaler(int scale, bool allowCpu = false)
    {
        _scale = scale;
        using var stream = typeof(Superscaler).Assembly.GetManifestResourceStream($"realesr-general-x{scale}.onnx")!;
        var model = new byte[stream.Length];
        stream.ReadExactly(model);
        try
        {
            using var options = Options();
            options.EnableMemoryPattern = false; // verlangt DirectML
            options.AppendExecutionProvider("DML", new() { ["performance_preference"] = "high_performance" });
            _session = new(model, options);
            Device = "DirectML";
        }
        catch (Exception e) when (e is OnnxRuntimeException or EntryPointNotFoundException or DllNotFoundException)
        {
            if (!allowCpu) throw new ConversionException("Superscaling braucht eine Grafikkarte mit DirectX 12: " + e.Message);
            using var options = Options();
            _session = new(model, options);
            Device = "CPU";
        }
    }

    public string Device { get; }

    /// <summary>2 oder 4, oder null, wenn das Bild nicht wächst. HDR bleibt außen vor, weil das Netz nur 8-Bit-SDR kennt.</summary>
    public static int? ScaleFor(Preset preset, VideoStream video)
    {
        if (!preset.Superscale || preset.FixedSize is not { } target) return null;
        var (w, h) = FfmpegArguments.FitSize(target, video.DisplayAspect);
        var (sourceW, sourceH) = video.DisplaySize;
        var growth = Math.Max((double)w / sourceW, (double)h / sourceH);
        // Unter 1 % Unterschied ist es nur Rundung.
        return !FfmpegArguments.ConvertsToBt709(video) || growth < 1.01 ? null : growth > 2 ? 4 : 2;
    }

    /// <summary>Liest rohe Bilder, vergrößert sie und schreibt sie weiter. Schließt <paramref name="output"/> am Ende.</summary>
    /// <returns>Anzahl der Bilder.</returns>
    public async Task<long> PumpAsync(Stream input, Stream output, int width, int height, CancellationToken cancel, StageMeter? meter = null)
    {
        // Lesen, Rechnen und Schreiben laufen gleichzeitig. Wenige Puffer kreisen, der Speicherbedarf bleibt fest.
        var inputSize = checked(width * height * 3);
        var (freeIn, freeOut) = (Ring(inputSize), Ring(checked(inputSize * _scale * _scale)));
        var (read, enlarged) = (Channel.CreateUnbounded<byte[]>(), Channel.CreateUnbounded<byte[]>());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        long frames = 0;

        async Task Read()
        {
            while (true)
            {
                var buffer = await freeIn.Reader.ReadAsync(stop.Token);
                if (await input.ReadAtLeastAsync(buffer, inputSize, throwOnEndOfStream: false, stop.Token) < inputSize) break;
                read.Writer.TryWrite(buffer);
            }
            read.Writer.Complete();
        }

        async Task Enlarge()
        {
            await foreach (var source in read.Reader.ReadAllAsync(stop.Token))
            {
                var result = await freeOut.Reader.ReadAsync(stop.Token);
                var start = Stopwatch.GetTimestamp();
                Enlarge1(source, result, width, height);
                meter?.AddGpu(Stopwatch.GetElapsedTime(start).TotalSeconds);
                freeIn.Writer.TryWrite(source);
                enlarged.Writer.TryWrite(result);
            }
            enlarged.Writer.Complete();
        }

        async Task Write()
        {
            await foreach (var buffer in enlarged.Reader.ReadAllAsync(stop.Token))
            {
                await output.WriteAsync(buffer, stop.Token);
                freeOut.Writer.TryWrite(buffer);
                frames++;
            }
            output.Close();
        }

        async Task StopOthersOnError(Func<Task> step)
        {
            try { await step(); }
            catch { stop.Cancel(); throw; }
        }

        var steps = new Func<Task>[] { Read, Enlarge, Write }.Select(s => Task.Run(() => StopOthersOnError(s))).ToArray();
        try { await Task.WhenAll(steps); }
        catch (Exception)
        {
            cancel.ThrowIfCancellationRequested();
            // Die Ursache melden, nicht die Abbrüche, die sie bei den anderen Schritten ausgelöst hat.
            if (steps.Select(s => s.Exception?.InnerException).FirstOrDefault(e => e is not null) is { } cause)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cause);
            throw;
        }
        return frames;
    }

    /// <summary>Vergrößert ein einzelnes RGB-Bild.</summary>
    public byte[] Enlarge(byte[] rgb, int width, int height)
    {
        var result = new byte[checked(rgb.Length * _scale * _scale)];
        Enlarge1(rgb, result, width, height);
        return result;
    }

    private void Enlarge1(byte[] source, byte[] result, int width, int height)
    {
        using var x = OrtValue.CreateTensorValueFromMemory(source, [1, height, width, 3]);
        using var y = OrtValue.CreateTensorValueFromMemory(result, [1, height * _scale, width * _scale, 3]);
        using var options = new RunOptions();
        _session.Run(options, ["input"], [x], ["output"], [y]);
    }

    private static Channel<byte[]> Ring(int size)
    {
        var ring = Channel.CreateUnbounded<byte[]>();
        for (var i = 0; i < 3; i++) ring.Writer.TryWrite(new byte[size]);
        return ring;
    }

    private static SessionOptions Options() => new() { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };

    public void Dispose() => _session.Dispose();
}
