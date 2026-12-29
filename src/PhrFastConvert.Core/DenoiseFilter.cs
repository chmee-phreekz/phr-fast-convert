using System.Diagnostics;

namespace PhrFastConvert.Core;

/// <summary>Entrauschen mit nlmeans oder, bei „Fast“, mit hqdn3d. Der Filter steht immer ganz vorn und sieht das unveränderte Original.</summary>
/// <param name="GlobalArguments">Gehören vor das erste -i.</param>
public sealed record DenoiseFilter(IReadOnlyList<string> GlobalArguments, string Filter)
{
    // So bleiben Bittiefe und Farbauflösung des Originals auf der Grafikkarte erhalten.
    private const string GpuFormats = "yuv420p|yuv422p|yuv444p|yuv420p10le|yuv422p10le|yuv444p10le";

    public static DenoiseFilter? For(Denoise level, VideoStream video, bool useGpu)
    {
        if (level == Denoise.Off) return null;
        // hqdn3d vergleicht auch mit dem Bild davor. Bei Halbbildern kommen deshalb die geraden und die ungeraden Zeilen in je eine Bildhälfte.
        if (level == Denoise.Fast)
            return new([], video.Interlaced ? "il=l=d:c=d,hqdn3d=4,il=l=i:c=i" : "hqdn3d=4");
        var options = $"s={(level == Denoise.Light ? 4 : 8)}:p=7:r=11";
        var filter = useGpu
            ? $"bench=start,format={GpuFormats},hwupload,nlmeans_vulkan={options},hwdownload,format={GpuFormats},bench=stop"
            : CpuFilter($"nlmeans={options}", video.PixelFormat);
        if (video.Interlaced)
        {
            // Halbbilder zeigen verschiedene Zeitpunkte. Jedes wird für sich entrauscht und wieder eingefügt.
            var (field, first) = video.TopFieldFirst ? ("tff", "top") : ("bff", "bottom");
            filter = $"setfield={field},separatefields,{filter},weave=first_field={first},setfield={field}";
        }
        return new(useGpu ? ["-loglevel", "level+info", "-init_hw_device", "vulkan=vk", "-filter_hw_device", "vk"] : [], filter);
    }

    // Auf der CPU kennt nlmeans nur 8 Bit. Deshalb rechnet es an einer 8-Bit-Kopie, und nur die Änderung kommt zum Original dazu.
    // So bleiben die feinen Abstufungen von 10 Bit erhalten.
    private static string CpuFilter(string nlmeans, string pixelFormat)
    {
        if (!StillImage.IsDeep(pixelFormat)) return nlmeans;
        var chroma = pixelFormat.Contains("422", StringComparison.Ordinal) || pixelFormat.StartsWith("p21", StringComparison.Ordinal) ? "422"
            : pixelFormat.Contains("444", StringComparison.Ordinal) || pixelFormat.StartsWith("gbr", StringComparison.Ordinal) ? "444" : "420";
        var (small, deep) = ($"yuv{chroma}p", $"yuv{chroma}p10le");
        return $"format={deep},split[dn1][dn2];[dn2]scale=sws_dither=none,format={small},split[dn3][dn4];[dn3]format={deep}[dn5];[dn4]{nlmeans},format={deep}[dn6];"
            // Rechnet Original − Kopie + entrauschte Kopie. sws_dither=none, weil sonst das Muster der Umwandlung im Bild bliebe.
            + "[dn1][dn5]blend=all_mode=grainextract[dn7];[dn7][dn6]blend=all_mode=grainmerge";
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
