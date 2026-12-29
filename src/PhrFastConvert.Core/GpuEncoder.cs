using System.Diagnostics;

namespace PhrFastConvert.Core;

/// <summary>Encoder einer Grafikkarte für H.264 und H.265.</summary>
/// <param name="Name">So heißt er in der Oberfläche.</param>
public sealed record GpuEncoder(string Name, string Suffix, string PixelFormat, IReadOnlyList<string> Options)
{
    /// <summary>Kürzel für den Fensterkopf.</summary>
    public string Label => Suffix.ToUpperInvariant();

    // Reihenfolge: eigene Grafikkarten vor der im Prozessor eingebauten.
    public static readonly IReadOnlyList<GpuEncoder> All =
    [
        new("NVIDIA NVENC", "nvenc", "yuv420p", ["-preset", "p5", "-tune", "hq", "-rc", "vbr", "-multipass", "qres", "-spatial-aq", "1", "-rc-lookahead", "20"]),
        new("AMD AMF", "amf", "nv12", ["-usage", "transcoding", "-quality", "quality", "-rc", "vbr_peak"]),
        new("Intel Quick Sync", "qsv", "nv12", ["-preset", "slow"]),
    ];

    /// <summary>
    /// Kodiert ein paar schwarze Bilder in der echten Größe. So fällt alles auf: fehlende Karte, alter Treiber, zu großes Bild, H.265 oder 10 Bit nicht möglich.
    /// </summary>
    /// <returns>Der erste Encoder, der funktioniert, oder null.</returns>
    public static async Task<GpuEncoder?> FindAsync(string ffmpeg, VideoCodec codec, int width, int height, CancellationToken cancel = default)
    {
        foreach (var encoder in All)
            if (await WorksAsync(ffmpeg, encoder, codec, width, height, cancel)) return encoder;
        return null;
    }

    internal static async Task<bool> WorksAsync(string ffmpeg, GpuEncoder encoder, VideoCodec codec, int width, int height, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in (string[])["-hide_banner", "-nostdin", "-f", "lavfi", "-i", $"color=black:s={width}x{height}:r=25", "-frames:v", "5",
                     .. FfmpegArguments.VideoEncoder(encoder, codec, 10), "-f", "null", "-"]) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var log = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            cancel.ThrowIfCancellationRequested();
            return false;
        }
        await log;
        return process.ExitCode == 0;
    }
}
