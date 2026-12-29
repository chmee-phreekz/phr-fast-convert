using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PhrFastConvert.Core;

/// <summary>Bilder, die als rohes RGB aus der Vergrößerung kommen.</summary>
/// <param name="Deep">16 statt 8 Bit pro Farbe.</param>
public sealed record RawPicture(int Width, int Height, string FrameRate, bool Deep = false);

/// <summary>Vergrößert Bilder mit Real-ESRGAN (realesr-general-x4v3) um den Faktor 2 oder 4.</summary>
public sealed class Superscaler : IDisposable
{
    private readonly InferenceSession _session;
    private readonly int _scale;
    private readonly bool _deep;

    /// <summary>Nimmt die stärkste Grafikkarte mit DirectX 12. Gibt es keine, rechnet die CPU, dann dauert ein Bild oft mehrere Sekunden.</summary>
    /// <param name="deep">Bilder mit 16 statt 8 Bit pro Farbe.</param>
    public Superscaler(int scale, bool deep = false)
    {
        _scale = scale;
        _deep = deep;
        // Alle Netze teilen sich die Gewichte. Aneinandergehängt ergeben beide Dateien das vollständige Modell.
        byte[] model = [.. Resource("weights"), .. Resource($"x{scale}{(deep ? "-16bit" : "")}")];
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
            using var options = Options();
            _session = new(model, options);
            Device = "CPU";
        }
    }

    /// <summary>Lädt das kleine Netz und vergrößert ein winziges Bild. Klappt das nicht, fehlt eine passende Grafikkarte.</summary>
    public static bool IsSupported()
    {
        try
        {
            using var scaler = new Superscaler(2);
            scaler.Enlarge(new byte[16 * 16 * 3], 16, 16);
            return scaler.OnGpu;
        }
        catch (Exception e) when (e is OnnxRuntimeException) { return false; }
    }

    private static byte[] Resource(string name)
    {
        using var stream = typeof(Superscaler).Assembly.GetManifestResourceStream($"realesr-general-{name}.onnx")!;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    public string Device { get; }
    public bool OnGpu => Device != "CPU";

    /// <summary>2 oder 4, oder null, wenn das Bild nicht wächst.</summary>
    public static int? ScaleFor(Preset preset, VideoStream video)
    {
        if (!preset.Superscale || preset.FixedSize is not { } target) return null;
        var (w, h) = FfmpegArguments.FitSize(target, video.DisplayAspect);
        var (sourceW, sourceH) = video.DisplaySize;
        var growth = Math.Max((double)w / sourceW, (double)h / sourceH);
        // Unter 1 % Unterschied ist es nur Rundung.
        return growth < 1.01 ? null : growth > 2 ? 4 : 2;
    }

    /// <summary>Liest rohe Bilder, vergrößert sie und schreibt sie weiter. Schließt <paramref name="output"/> am Ende.</summary>
    /// <returns>Anzahl der Bilder.</returns>
    public async Task<long> PumpAsync(Stream input, Stream output, int width, int height, CancellationToken cancel, StageMeter? meter = null)
    {
        // Lesen, Rechnen und Schreiben laufen gleichzeitig. Wenige Puffer kreisen, der Speicherbedarf bleibt fest.
        var inputSize = checked(width * height * (_deep ? 6 : 3));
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
        var type = _deep ? TensorElementType.UInt16 : TensorElementType.UInt8;
        unsafe
        {
            fixed (byte* from = source, to = result)
            {
                using var x = OrtValue.CreateTensorValueWithData(OrtMemoryInfo.DefaultInstance, type, [1, height, width, 3], (nint)from, source.Length);
                using var y = OrtValue.CreateTensorValueWithData(OrtMemoryInfo.DefaultInstance, type, [1, height * _scale, width * _scale, 3], (nint)to, result.Length);
                using var options = new RunOptions();
                _session.Run(options, ["input"], [x], ["output"], [y]);
            }
        }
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
