using System.Diagnostics;
using System.Text.RegularExpressions;

namespace PhrFastConvert.Core;

/// <summary>Entrauschen mit nlmeans oder, bei „Fast“, mit hqdn3d. Der Filter steht immer ganz vorn und sieht das unveränderte Original.</summary>
/// <param name="GlobalArguments">Gehören vor das erste -i.</param>
public sealed record DenoiseFilter(IReadOnlyList<string> GlobalArguments, string Filter)
{
    public static DenoiseFilter? For(Denoise level, VideoStream video, GpuDevice? gpu)
    {
        if (level == Denoise.Off) return null;
        // hqdn3d vergleicht auch mit dem Bild davor. Bei Halbbildern kommen deshalb die geraden und die ungeraden Zeilen in je eine Bildhälfte.
        if (level == Denoise.Fast)
            return new([], video.Interlaced ? "il=l=d:c=d,hqdn3d=4,il=l=i:c=i" : "hqdn3d=4");
        const string size = "p=7:r=11";
        var light = level == Denoise.Light;
        var filter = gpu?.Api switch
        {
            "Vulkan" => OnGpu($"nlmeans_vulkan=s={(light ? 4 : 8)}:{size}", Format(video)),
            // nlmeans_opencl wirkt bei gleichem Wert etwas stärker. 3 und 6 kommen dem CPU-Filter mit 4 und 8 am nächsten.
            "OpenCL" => KeepDepth(OnGpu($"nlmeans_opencl=s={(light ? 3 : 6)}:{size}", Format(video, deep: false, no422: true)), video),
            _ => KeepDepth($"nlmeans=s={(light ? 4 : 8)}:{size}", video),
        };
        if (video.Interlaced)
        {
            // Halbbilder zeigen verschiedene Zeitpunkte. Jedes wird für sich entrauscht und wieder eingefügt.
            var (field, first) = video.TopFieldFirst ? ("tff", "top") : ("bff", "bottom");
            filter = $"setfield={field},separatefields,{filter},weave=first_field={first},setfield={field}";
        }
        return new(gpu is not null ? ["-loglevel", "level+info", "-init_hw_device", gpu.Argument, "-filter_hw_device", "gpu"] : [], filter);
    }

    private static string OnGpu(string filter, string format) => $"bench=start,format={format},hwupload,{filter},hwdownload,format={format},bench=stop";

    // Auf der CPU und mit OpenCL kennt nlmeans nur 8 Bit. Deshalb rechnet es an einer 8-Bit-Kopie, und nur die Änderung kommt zum Original dazu.
    // So bleiben die feinen Abstufungen von 10 Bit erhalten.
    private static string KeepDepth(string nlmeans, VideoStream video)
    {
        if (!StillImage.IsDeep(video.PixelFormat)) return nlmeans;
        var (small, deep) = (Format(video, deep: false), Format(video));
        // Rechnet Original − Kopie + entrauschte Kopie. sws_dither=none, weil sonst das Muster der Umwandlung im Bild bliebe.
        return $"format={deep},split[dn1][dn2];[dn2]scale=sws_dither=none,format={small},split[dn3][dn4];[dn3]format={deep}[dn5];[dn4]{nlmeans},format={deep}[dn6];"
            + "[dn1][dn5]blend=all_mode=grainextract[dn7];[dn7][dn6]blend=all_mode=grainmerge";
    }

    /// <summary>YUV-Format mit der Farbauflösung des Originals, mit 8 oder 10 Bit.</summary>
    private static string Format(VideoStream video, bool? deep = null, bool no422 = false)
    {
        var name = video.PixelFormat;
        bool Has(string part) => name.Contains(part, StringComparison.Ordinal);
        var chroma = Has("422") || name.StartsWith("p21", StringComparison.Ordinal) ? no422 ? "444" : "422" : Has("444") || Has("rgb") || Has("bgr") || Has("gbr") ? "444" : "420";
        return $"yuv{chroma}p{(deep ?? StillImage.IsDeep(name) ? "10le" : "")}";
    }

    /// <summary>
    /// Sucht die stärkste Grafikkarte, die das Entrauschen wirklich schafft. Ist keine dabei, bleibt der viel langsamere CPU-Filter.
    /// Ohne eigene Auswahl nähme FFmpeg einfach die erste, im Laptop oft die im Prozessor eingebaute.
    /// </summary>
    public static async Task<GpuDevice?> FindGpuAsync(string ffmpeg, CancellationToken cancel = default)
    {
        var lists = await Task.WhenAll(ListAsync("Vulkan"), ListAsync("OpenCL"));
        foreach (var device in GpuDevice.Rank(lists[0], lists[1]))
        {
            var filter = For(Denoise.Light, new(0, 320, 240, 1, false, false, "", ""), device)!;
            var (ok, _) = await ProbeAsync(ffmpeg, [.. filter.GlobalArguments, "-f", "lavfi", "-i", "testsrc2=s=320x240",
                "-vf", filter.Filter, "-frames:v", "1", "-f", "null", "-"], cancel);
            if (ok) return device;
        }
        return null;

        // Bei mehreren OpenCL-Geräten endet dieser Aufruf mit einem Fehler, die Liste steht trotzdem da.
        async Task<string> ListAsync(string api) => (await ProbeAsync(ffmpeg, ["-loglevel", "verbose", "-init_hw_device", api.ToLowerInvariant(),
            "-f", "lavfi", "-i", "color=s=16x16", "-frames:v", "1", "-f", "null", "-"], cancel)).Log;
    }

    private static async Task<(bool Ok, string Log)> ProbeAsync(string ffmpeg, IReadOnlyList<string> args, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in (string[])["-hide_banner", "-nostdin", .. args]) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var log = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            cancel.ThrowIfCancellationRequested();
            return (false, "");
        }
        return (process.ExitCode == 0, await log);
    }
}

/// <summary>Grafikkarte für das Entrauschen.</summary>
/// <param name="Api">„Vulkan“ oder „OpenCL“.</param>
/// <param name="Index">Nummer in der Liste von FFmpeg.</param>
public sealed partial record GpuDevice(string Api, string Index, string Name)
{
    public string Argument => $"{Api.ToLowerInvariant()}=gpu:{Index}";

    /// <summary>Eigene Grafikkarten zuerst, dann die im Prozessor eingebauten. Bei gleicher Karte Vulkan vor OpenCL, weil es 10 Bit direkt kann.</summary>
    internal static IReadOnlyList<GpuDevice> Rank(string vulkanLog, string openClLog)
    {
        // Software-Geräte rechnen auf der CPU und sind langsamer als der CPU-Filter.
        var vulkan = VulkanLine().Matches(vulkanLog).Where(m => m.Groups[3].Value is not "software")
            .Select(m => (Device: new GpuDevice("Vulkan", m.Groups[1].Value, m.Groups[2].Value), Strong: m.Groups[3].Value == "discrete"));
        var openCl = OpenClLine().Matches(openClLog)
            .Select(m => (Device: new GpuDevice("OpenCL", m.Groups[1].Value, m.Groups[2].Value.Trim()), Strong: StrongCard().IsMatch(m.Groups[2].Value)))
            .Where(d => !Processor().IsMatch(d.Device.Name));
        return vulkan.Concat(openCl).OrderByDescending(d => d.Strong).Select(d => d.Device).ToArray();
    }

    [GeneratedRegex(@"^\[Vulkan[^\]]*\]\s+(?:\[\w+\]\s+)?(\d+): (.+) \((\w+)\) \(0x", RegexOptions.Multiline)]
    private static partial Regex VulkanLine();

    [GeneratedRegex(@"^\[OpenCL[^\]]*\]\s+(?:\[\w+\]\s+)?(\d+\.\d+): (.+)$", RegexOptions.Multiline)]
    private static partial Regex OpenClLine();

    // OpenCL sagt nicht, ob eine Karte eingebaut ist. Integrierte heißen etwa „AMD Radeon(TM) Graphics“, „gfx90c“ oder „Intel UHD“.
    [GeneratedRegex(@"NVIDIA|GeForce|Radeon (RX|Pro)|Arc", RegexOptions.IgnoreCase)]
    private static partial Regex StrongCard();

    [GeneratedRegex(@"\bcpu\b|\bCPU @|Ryzen|Core\(TM\)|Portable Computing", RegexOptions.IgnoreCase)]
    private static partial Regex Processor();
}
