using System.Diagnostics;

namespace PhrFastConvert.Core;

/// <summary>H.264-Encoder einer Grafikkarte.</summary>
/// <param name="Name">So heißt er in der Oberfläche.</param>
public sealed record GpuEncoder(string Name, string Codec, string PixelFormat, IReadOnlyList<string> Options)
{
    // Reihenfolge: eigene Grafikkarten vor der im Prozessor eingebauten.
    public static readonly IReadOnlyList<GpuEncoder> All =
    [
        new("NVIDIA NVENC", "h264_nvenc", "yuv420p", ["-preset", "p5", "-tune", "hq", "-rc", "vbr", "-multipass", "qres", "-spatial-aq", "1", "-rc-lookahead", "20"]),
        new("AMD AMF", "h264_amf", "nv12", ["-usage", "transcoding", "-quality", "quality", "-rc", "vbr_peak"]),
        new("Intel Quick Sync", "h264_qsv", "nv12", ["-preset", "slow"]),
    ];

    /// <summary>
    /// Kodiert ein paar schwarze Bilder in der echten Größe. So fällt alles auf: fehlende Karte, alter Treiber, zu großes Bild.
    /// </summary>
    /// <returns>Der erste Encoder, der funktioniert, oder null.</returns>
    public static async Task<GpuEncoder?> FindAsync(string ffmpeg, int width, int height, CancellationToken cancel = default)
    {
        foreach (var encoder in All)
            if (await WorksAsync(ffmpeg, encoder, width, height, cancel)) return encoder;
        return null;
    }

    private static async Task<bool> WorksAsync(string ffmpeg, GpuEncoder encoder, int width, int height, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in (string[])["-hide_banner", "-nostdin", "-f", "lavfi", "-i", $"color=black:s={width}x{height}:r=25", "-frames:v", "5",
                     .. FfmpegArguments.VideoEncoder(encoder, 10), "-f", "null", "-"]) start.ArgumentList.Add(a);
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
