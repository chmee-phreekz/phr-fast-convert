using System.Diagnostics;

namespace PhrFastConvert.Core;

/// <summary>Entrauschen mit nlmeans. Der Filter steht immer ganz vorn und sieht das unveränderte Original.</summary>
/// <param name="GlobalArguments">Gehören vor das erste -i.</param>
public sealed record DenoiseFilter(IReadOnlyList<string> GlobalArguments, string Filter)
{
    // So bleiben Bittiefe und Farbauflösung des Originals auf der Grafikkarte erhalten.
    private const string GpuFormats = "yuv420p|yuv422p|yuv444p|yuv420p10le|yuv422p10le|yuv444p10le";

    public static DenoiseFilter? For(Denoise level, VideoStream video, bool useGpu)
    {
        if (level == Denoise.Off) return null;
        var options = $"s={(level == Denoise.Light ? 4 : 8)}:p=7:r=11";
        var filter = useGpu
            ? $"bench=start,format={GpuFormats},hwupload,nlmeans_vulkan={options},hwdownload,format={GpuFormats},bench=stop"
            : $"nlmeans={options}";
        if (video.Interlaced)
        {
            // Halbbilder zeigen verschiedene Zeitpunkte. Jedes wird für sich entrauscht und wieder eingefügt.
            var (field, first) = video.TopFieldFirst ? ("tff", "top") : ("bff", "bottom");
            filter = $"setfield={field},separatefields,{filter},weave=first_field={first},setfield={field}";
        }
        return new(useGpu ? ["-loglevel", "level+info", "-init_hw_device", "vulkan=vk", "-filter_hw_device", "vk"] : [], filter);
    }

    /// <summary>Entrauscht ein Testbild auf der Grafikkarte. Klappt das nicht, bleibt nur der viel langsamere CPU-Filter.</summary>
    public static async Task<bool> GpuWorksAsync(string ffmpeg, CancellationToken cancel = default)
    {
        var gpu = For(Denoise.Light, new(0, 320, 240, 1, false, false, "", ""), useGpu: true)!;
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in (string[])["-hide_banner", "-nostdin", .. gpu.GlobalArguments, "-f", "lavfi", "-i", "testsrc2=s=320x240",
                     "-vf", gpu.Filter, "-frames:v", "1", "-f", "null", "-"]) start.ArgumentList.Add(a);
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
