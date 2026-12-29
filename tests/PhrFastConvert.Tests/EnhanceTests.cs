using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using PhrFastConvert.Core;
using Xunit;
using Xunit.Abstractions;

namespace PhrFastConvert.Tests;

/// <summary>Denoising und Superscaling mit echtem FFmpeg. Ohne Grafikkarte rechnet die CPU, daher winzige Bilder.</summary>
public sealed class EnhanceTests(ITestOutputHelper log) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("phr ö%d ").FullName;
    private readonly Converter _converter = Cpu();

    public void Dispose() => Directory.Delete(_folder, true);

    private static Converter Cpu()
    {
        var folder = Environment.GetEnvironmentVariable("PATH")!.Split(Path.PathSeparator)
            .First(f => File.Exists(Path.Combine(f, "ffmpeg")) || File.Exists(Path.Combine(f, "ffmpeg.exe")));
        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        return new(Path.Combine(folder, "ffmpeg" + suffix), Path.Combine(folder, "ffprobe" + suffix));
    }

    private static string Run(string arguments, params string[] more)
    {
        var start = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, RedirectStandardError = true };
        foreach (var a in ("-hide_banner -nostdin -y " + arguments).Split(' ').Concat(more)) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var text = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, text);
        return text;
    }

    private string Make(string name, string arguments)
    {
        var path = Path.Combine(_folder, name);
        Run(arguments, "file:" + path);
        return path;
    }

    private static readonly VideoStream Interlaced = new(0, 720, 576, 1, false, true, "", "", TopFieldFirst: true);
    private static readonly Preset Enhanced = new(Targets.Hd, Quality.Small, AudioMode.Passthrough, Denoise: Denoise.Strong, Superscale: true);
    private static readonly MediaInfo Info = new(1, Interlaced, []);

    private static string Filter(IReadOnlyList<string> args) => args[args.ToList().IndexOf("-vf") + 1];

    [Theory]
    [InlineData(Denoise.Strong, "Vulkan")]
    [InlineData(Denoise.Strong, "OpenCL")]
    [InlineData(Denoise.Strong, "")]
    [InlineData(Denoise.Fast, "Vulkan")]
    public void Denoising_comes_before_every_other_step(Denoise level, string api)
    {
        var denoise = DenoiseFilter.For(level, Interlaced, api.Length > 0 ? new(api, "1", "") : null);
        var direct = Filter(FfmpegArguments.Convert("a", "b", Enhanced, Info, new Dictionary<int, double>(), denoise));
        var decode = Filter(FfmpegArguments.DecodeRaw("a", Enhanced, Interlaced, denoise, "50/1"));
        Assert.StartsWith(denoise!.Filter + ",bwdif,fps=", direct);
        Assert.StartsWith(denoise.Filter + ",bwdif,fps=", decode);
    }

    // hwdownload liefert nur das Format, das hochgeladen wurde. Stünde danach eine Auswahl, könnte FFmpeg ein anderes erwarten und abbrechen.
    [Theory]
    [InlineData("yuv420p", "yuv420p", "yuv420p")]
    [InlineData("yuv422p10le", "yuv422p10le", "yuv444p")]
    [InlineData("yuva444p12le", "yuv444p10le", "yuv444p")]
    [InlineData("yuv420p10le", "yuv420p10le", "yuv420p")]
    [InlineData("rgb24", "yuv444p", "yuv444p")]
    public void Denoising_on_the_graphics_card_uses_one_fixed_format(string source, string vulkan, string openCl)
    {
        foreach (var (api, format) in new[] { ("Vulkan", vulkan), ("OpenCL", openCl) })
        {
            var filter = DenoiseFilter.For(Denoise.Light, new(0, 640, 360, 1, false, false, "", "", PixelFormat: source), new(api, "0", ""))!.Filter;
            Assert.Matches($@"format={format},hwupload,[^,]+,hwdownload,format={format}[,\]]", filter);
        }
    }

    [Theory]
    [InlineData(Sharpen.Light, "cas=0.4")]
    [InlineData(Sharpen.Medium, "cas=0.8")]
    public void Sharpening_is_the_last_step(Sharpen level, string filter)
    {
        var preset = Enhanced with { Sharpen = level };
        var none = new Dictionary<int, double>();
        Assert.Matches($"scale=[^,]*,format=yuv420p,{filter}:planes=1,setsar=1$", Filter(FfmpegArguments.Convert("a", "b", preset, Info, none)));
        Assert.Matches($"scale=[^,]*,format=yuv420p,{filter}:planes=1,setsar=1,setparams=[^,]*$",
            Filter(FfmpegArguments.Convert("a", "b", preset, Info, none, raw: new(640, 360, "25/1"))));
        Assert.DoesNotContain("cas", Filter(FfmpegArguments.Convert("a", "b", Enhanced, Info, none)));
    }

    [Fact]
    public void Gpu_encoder_replaces_the_cpu_and_keeps_the_bitrate()
    {
        static string After(IReadOnlyList<string> args, string option) => args[args.ToList().IndexOf(option) + 1];
        var none = new Dictionary<int, double>();
        foreach (var (codec, cpuName, gpuPrefix, format, profile) in new[]
        {
            (VideoCodec.X264, "libx264", "h264_", "yuv420p", "high"),
            (VideoCodec.X265, "libx265", "hevc_", "yuv420p", "main"),
            (VideoCodec.X265TenBit, "libx265", "hevc_", "yuv420p10le", "main10"),
        })
        {
            var preset = Enhanced with { Codec = codec };
            var cpu = FfmpegArguments.Convert("a", "b", preset, Info, none);
            Assert.Equal((cpuName, format, profile), (After(cpu, "-c:v"), After(cpu, "-pix_fmt"), After(cpu, "-profile:v")));
            foreach (var gpu in GpuEncoder.All)
            {
                var args = FfmpegArguments.Convert("a", "b", preset, Info, none, encoder: gpu);
                Assert.Equal((gpuPrefix + gpu.Suffix, profile), (After(args, "-c:v"), After(args, "-profile:v")));
                Assert.Equal(codec == VideoCodec.X265TenBit, After(args, "-pix_fmt") == "p010le");
                Assert.Equal(After(cpu, "-b:v"), After(args, "-b:v"));
            }
        }
    }

    [Fact]
    public async Task Without_a_gpu_encoder_the_cpu_is_used_and_reported()
    {
        // Größer als jede Grafikkarte H.264 kodieren kann. So gilt der Test auch auf Rechnern mit passender Karte.
        var source = Make("breit.mkv", "-f lavfi -i testsrc2=s=8192x64:d=0.2 -c:v ffv1");
        var used = "";
        var result = await _converter.ConvertAsync(source, 1, new(Targets.Original, Quality.Small, AudioMode.Aac, Encoder: VideoEncoder.Gpu), onEncoder: name => used = name);
        Assert.Equal(Converter.CpuFallback, used);
        Assert.Equal((8192, "h264"), ((await _converter.ProbeAsync(result)).Video!.Width, (await _converter.ProbeAsync(result)).Video!.Codec));
    }

    [Fact]
    public void All_options_are_off_by_default()
    {
        Assert.All(Preset.Defaults, p => Assert.Equal((Denoise.Off, false, Sharpen.Off, VideoEncoder.Cpu, VideoCodec.X264), (p.Denoise, p.Superscale, p.Sharpen, p.Encoder, p.Codec)));
        Assert.Null(DenoiseFilter.For(Denoise.Off, Interlaced, null));
    }

    [Theory]
    [InlineData(1920, 1080, null)]
    [InlineData(1280, 720, null)]
    [InlineData(960, 540, 2)]
    [InlineData(640, 360, 2)]
    [InlineData(320, 180, 4)]
    public void Superscaling_is_used_only_when_the_picture_grows(int w, int h, int? scale)
    {
        var video = new VideoStream(0, w, h, 1, false, false, "bt709", "bt709");
        Assert.Equal(scale, Superscaler.ScaleFor(Enhanced, video));
    }

    [Theory]
    [InlineData("bt709")]
    [InlineData("smpte170m")]
    public async Task Superscaled_video_keeps_picture_colours_length_and_sound(string matrix)
    {
        var scale = matrix == "bt709" ? "bt709" : "bt601";
        var source = Make("Klein.mp4", "-f lavfi -i smptebars=s=320x180:r=30000/1001:d=0.3 -f lavfi -i sine=d=0.3 "
            + $"-vf scale=out_color_matrix={scale}:out_range=tv,format=yuv420p,setparams=colorspace={matrix} -crf 10 -c:a aac");
        var watch = Stopwatch.StartNew();
        var result = await _converter.ConvertAsync(source, 1, Enhanced with { Denoise = Denoise.Off, Sharpen = Sharpen.Medium });
        log.WriteLine($"{watch.Elapsed.TotalSeconds:0.0} s");

        var info = await _converter.ProbeAsync(result);
        Assert.Equal((1280, 720, 1.0, "bt709", "30000/1001"),
            (info.Video!.Width, info.Video.Height, info.Video.PixelAspect, info.Video.Matrix, info.Video.FrameRate));
        Assert.Contains("frame=    9 ", Run("-i", result, "-map", "0:v", "-f", "null", "-"));
        Assert.Equal(Md5(source), Md5(result));

        // Mitte jedes Farbbalkens vergleichen. Eine verwechselte Farbmatrix läge um 15 und mehr Stufen daneben.
        byte[] before = Bars(source, scale), after = Bars(result, "bt709");
        log.WriteLine($"{string.Join(' ', before)}\n{string.Join(' ', after)}");
        Assert.All(before.Zip(after), pair => Assert.InRange(Math.Abs(pair.First - pair.Second), 0, 6));
    }

    private static byte[] Bars(string file, string matrix)
    {
        var target = file + ".rgb";
        Run("-i", file, "-frames:v", "1", "-vf",
            $"scale=320:180:in_color_matrix={matrix}:flags=area+accurate_rnd+full_chroma_int,format=rgb24", "-f", "rawvideo", "file:" + target);
        var pixels = File.ReadAllBytes(target);
        return Enumerable.Range(0, 7).SelectMany(bar => pixels.Skip((60 * 320 + bar * 46 + 22) * 3).Take(3)).ToArray();
    }

    private static string Md5(string file)
    {
        var target = file + ".md5";
        Run("-i", file, "-map", "0:a", "-c", "copy", "-f", "md5", "file:" + target);
        return File.ReadAllText(target);
    }

    [Fact]
    public async Task Denoised_video_is_closer_to_the_clean_original()
    {
        var reference = Make("sauber.mp4", "-f lavfi -i testsrc=s=1280x720:d=0.2:r=25 -vf gblur=8 -pix_fmt yuv420p -crf 5");
        var noisy = Path.Combine(_folder, "rauschen.mp4");
        Run("-i", reference, "-vf", "noise=alls=10:allf=t", "-crf", "5", noisy);
        var plain = new Preset(Targets.Hd, Quality.Big, AudioMode.Passthrough);
        var off = Psnr(await _converter.ConvertAsync(noisy, 1, plain), reference);
        var fast = Psnr(await _converter.ConvertAsync(noisy, 4, plain with { Denoise = Denoise.Fast }), reference);
        var light = Psnr(await _converter.ConvertAsync(noisy, 2, plain with { Denoise = Denoise.Light }), reference);
        var strong = Psnr(await _converter.ConvertAsync(noisy, 3, plain with { Denoise = Denoise.Strong }), reference);
        log.WriteLine($"aus {off}, schnell {fast}, leicht {light}, stark {strong}");
        Assert.True(fast > off + 0.5 && light > off + 1 && strong > light, "Entrauschen verbessert das Bild nicht");
    }

    private static double Psnr(string a, string b) => double.Parse(
        Regex.Match(Run("-i", a, "-i", b, "-lavfi",
            // Gleiche Kennung auf beiden Seiten, sonst rechnet FFmpeg vor dem Vergleich die Farben um.
            "[0]setparams=colorspace=bt709[a];[1]setparams=colorspace=bt709[b];[a][b]psnr", "-f", "null", "-"), @"average:([\d.]+)").Groups[1].Value, CultureInfo.InvariantCulture);

    [Fact]
    public async Task Interlaced_and_rotated_sources_work_with_both_options()
    {
        var dv = Make("dv.mkv", "-f lavfi -i testsrc2=s=180x144:r=50:d=0.24 -vf tinterlace=interleave_top,setsar=16/15,setfield=tff -c:v mpeg2video -flags +ildct+ilme -b:v 4M");
        var info = await _converter.ProbeAsync(dv);
        Assert.True(info.Video!.Interlaced);
        var result = (await _converter.ProbeAsync(await _converter.ConvertAsync(dv, 1, Enhanced))).Video!;
        Assert.Equal((960, 720, 1.0, "25/1"), (result.Width, result.Height, result.PixelAspect, result.FrameRate));

        var flat = Make("flach.mp4", "-f lavfi -i testsrc2=s=320x180:r=25:d=0.12");
        var tall = Path.Combine(_folder, "hoch.mp4");
        Run("-display_rotation 90", "-i", flat, "-c", "copy", tall);
        result = (await _converter.ProbeAsync(await _converter.ConvertAsync(tall, 1, Enhanced))).Video!;
        Assert.Equal((404, 720), (result.Width, result.Height));
    }

    [Fact]
    public async Task Cancelling_superscaling_stops_quickly_and_leaves_nothing_behind()
    {
        var source = Make("lang.mp4", "-f lavfi -i testsrc2=s=320x180:r=25:d=20");
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _converter.ConvertAsync(source, 1, Enhanced, null, cancel.Token).WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal([source], Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Failing_ffmpeg_during_superscaling_is_reported()
    {
        var source = Make("kaputt.mp4", "-f lavfi -i testsrc2=s=320x180:r=25:d=0.2");
        var bytes = File.ReadAllBytes(source);
        var mdat = bytes.AsSpan().IndexOf("mdat"u8);
        bytes.AsSpan(mdat + 4, 2000).Clear();
        File.WriteAllBytes(source, bytes);
        await Assert.ThrowsAsync<ConversionException>(() => _converter.ConvertAsync(source, 1, Enhanced).WaitAsync(TimeSpan.FromSeconds(60)));
    }

    [Fact]
    public void Reports_which_device_enlarges_the_picture()
    {
        using var scaler = new Superscaler(2);
        log.WriteLine(scaler.Device);
    }

    [Fact]
    public async Task Superscaling_on_the_cpu_is_reported()
    {
        using var scaler = new Superscaler(2);
        var reported = false;
        await _converter.ConvertAsync(Make("bild.png", "-f lavfi -i testsrc2=s=64x36 -frames:v 1 -c:v png -f image2pipe"), 1,
            Enhanced with { Denoise = Denoise.Off }, onSlowSuperscale: () => reported = true);
        Assert.Equal(!scaler.OnGpu, reported);
    }

    [Fact]
    public async Task Hardware_detection_agrees_with_what_really_works()
    {
        var watch = Stopwatch.StartNew();
        var hardware = await _converter.DetectHardwareAsync();
        log.WriteLine($"{hardware.Label} ({watch.Elapsed.TotalSeconds:0.0} s)");
        using var scaler = new Superscaler(2);
        Assert.Equal(scaler.OnGpu, hardware.DirectX12);
    }
}
