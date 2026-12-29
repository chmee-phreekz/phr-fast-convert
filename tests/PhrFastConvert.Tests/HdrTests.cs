using System.Diagnostics;
using System.Text.Json;
using PhrFastConvert.Core;
using Xunit;

namespace PhrFastConvert.Tests;

/// <summary>HDR mit echtem FFmpeg: erhalten mit 10 Bit, sonst nach SDR umgerechnet.</summary>
public sealed class HdrTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("phr hdr ").FullName;
    private readonly Converter _converter;

    public HdrTests()
    {
        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        var folder = Environment.GetEnvironmentVariable("PATH")!.Split(Path.PathSeparator).First(f => File.Exists(Path.Combine(f, "ffmpeg" + suffix)));
        _converter = new(Path.Combine(folder, "ffmpeg" + suffix), Path.Combine(folder, "ffprobe" + suffix)) { AllowSuperscalingOnCpu = true };
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private static byte[] Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var errors = p.StandardError.ReadToEndAsync();
        var output = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(output);
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, errors.Result);
        return output.ToArray();
    }

    // Farbbalken, deren SDR-Weiß in HDR bei 150 Nits liegt. So ist bekannt, was nach der Umrechnung herauskommen soll.
    private const string Bars = "smptebars=s=320x180:r=25:d=0.4,format=gbrp,setparams=range=pc:color_primaries=bt709:color_trc=bt709";

    private string MakeHdr(string transfer = "smpte2084", string light = "1000,400")
    {
        var path = Path.Combine(_folder, $"Quelle-{transfer}.mp4");
        Run("ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", Bars,
            "-vf", $"zscale=t=linear:npl=150,format=gbrpf32le,zscale=t={transfer}:p=bt2020:m=bt2020nc:r=tv:npl=150,format=yuv420p10le",
            "-c:v", "libx265", "-crf", "4", "-x265-params",
            "log-level=error:repeat-headers=1" + (transfer == "smpte2084"
                ? $":master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,50):max-cll={light}" : ""), "file:" + path);
        return path;
    }

    private static JsonElement Frame(string path) => JsonDocument.Parse(Run("ffprobe", "-v", "error", "-of", "json", "-select_streams", "v:0",
        "-show_frames", "-read_intervals", "%+#1", "file:" + path)).RootElement.GetProperty("frames")[0];

    private static string Colors(JsonElement frame) => string.Join(" ",
        new[] { "pix_fmt", "color_space", "color_primaries", "color_transfer", "color_range" }.Select(n => frame.TryGetProperty(n, out var v) ? v.GetString() : "-"));

    private static string Light(JsonElement frame)
    {
        var text = new List<string>();
        if (frame.TryGetProperty("side_data_list", out var list))
            foreach (var d in list.EnumerateArray())
            {
                if (d.TryGetProperty("max_luminance", out var max)) text.Add($"{max} {d.GetProperty("min_luminance")} {d.GetProperty("green_x")}");
                if (d.TryGetProperty("max_content", out var cll)) text.Add($"{cll} {d.GetProperty("max_average")}");
            }
        return string.Join(", ", text);
    }

    private static byte[] Rgb(params string[] input) =>
        Run("ffmpeg", ["-v", "error", .. input, "-frames:v", "1", "-vf", "scale=320:180:flags=area+accurate_rnd+full_chroma_int,format=rgb24", "-f", "rawvideo", "-"]);

    private static readonly Preset Hd = new(Targets.Hd, Quality.Big, AudioMode.Aac);

    [Theory]
    [InlineData("smpte2084", false, Denoise.Off)]
    [InlineData("smpte2084", true, Denoise.Off)]
    [InlineData("arib-std-b67", false, Denoise.Light)]
    [InlineData("arib-std-b67", true, Denoise.Fast)]
    public async Task Ten_bit_keeps_hdr_and_its_metadata(string transfer, bool superscale, Denoise denoise)
    {
        var source = MakeHdr(transfer);
        var result = await _converter.ConvertAsync(source, 1, Hd with { Codec = VideoCodec.X265TenBit, Superscale = superscale, Denoise = denoise, Sharpen = Sharpen.Light });
        var frame = Frame(result);
        Assert.Equal($"yuv420p10le bt2020nc bt2020 {transfer} tv", Colors(frame));
        Assert.Equal(transfer == "smpte2084" ? "10000000/10000 50/10000 13250/50000, 1000 400" : "", Light(frame));
        Assert.Equal(1280, frame.GetProperty("width").GetInt32());

        var video = (await _converter.ProbeAsync(result));
        Assert.Equal((0.4, "25/1"), (Math.Round(video.DurationSeconds, 2), video.Video!.FrameRate));
        // Dieselben Farben, hier direkt an den HDR-Werten verglichen.
        AssertClose(Rgb("-i", "file:" + source), Rgb("-i", "file:" + result));
    }

    [Theory]
    [InlineData("smpte2084", VideoCodec.X264, false)]
    [InlineData("smpte2084", VideoCodec.X265, true)]
    [InlineData("arib-std-b67", VideoCodec.X264, true)]
    [InlineData("arib-std-b67", VideoCodec.X265, false)]
    public async Task Eight_bit_converts_hdr_to_sdr(string transfer, VideoCodec codec, bool superscale)
    {
        var result = await _converter.ConvertAsync(MakeHdr(transfer), 1, Hd with { Codec = codec, Superscale = superscale });
        var frame = Frame(result);
        Assert.Equal("yuv420p bt709 bt709 bt709 tv", Colors(frame));
        Assert.Equal("", Light(frame));
        // Die hellsten Balken werden etwas gestaucht, der Farbton bleibt.
        AssertClose(Rgb("-f", "lavfi", "-i", Bars), Rgb("-i", "file:" + result), 45);
    }

    [Fact]
    public async Task Sdr_in_ten_bit_stays_sdr()
    {
        var source = Path.Combine(_folder, "sdr.mov");
        Run("ffmpeg", "-v", "error", "-f", "lavfi", "-i", "smptebars=s=640x360:r=25:d=0.4",
            "-vf", "scale=out_color_matrix=bt709:out_range=tv,format=yuv422p10le,setparams=colorspace=bt709:color_trc=bt709:color_primaries=bt709", "-c:v", "prores_ks", "file:" + source);
        var result = await _converter.ConvertAsync(source, 1, Hd with { Codec = VideoCodec.X265TenBit, Denoise = Denoise.Strong });
        Assert.Equal("yuv420p10le bt709 bt709 bt709 tv", Colors(Frame(result)));
        AssertClose(Rgb("-i", "file:" + source), Rgb("-i", "file:" + result));
    }

    [Fact]
    public async Task Peak_brightness_comes_from_the_metadata()
    {
        Assert.Equal(1000, (await _converter.ProbeAsync(MakeHdr())).Video!.PeakNits);
        Assert.Equal(4000, (await _converter.ProbeAsync(MakeHdr(light: "4000,400"))).Video!.PeakNits);
        Assert.Equal(300, (await _converter.ProbeAsync(MakeHdr(light: "5,1"))).Video!.PeakNits);
    }

    [Fact]
    public void Dolby_vision_without_a_usable_picture_is_recognised()
    {
        static MediaInfo Parse(int profile) => MediaInfo.Parse($$"""
            {"format":{},"streams":[{"index":0,"codec_type":"video","width":3840,"height":2160,
             "side_data_list":[{"side_data_type":"DOVI configuration record","dv_profile":{{profile}}}]}]}
            """);
        Assert.True(Parse(5).Video!.NeedsDolbyVision);
        Assert.False(Parse(8).Video!.NeedsDolbyVision);
    }

    // Mitten in den sieben Balken, abseits der Kanten.
    private static void AssertClose(byte[] expected, byte[] actual, int tolerance = 8)
    {
        for (var bar = 0; bar < 7; bar++)
        {
            var at = (60 * 320 + 23 + bar * 45) * 3;
            var (e, a) = (expected.AsSpan(at, 3).ToArray(), actual.AsSpan(at, 3).ToArray());
            Assert.True(e.Zip(a).All(p => Math.Abs(p.First - p.Second) <= tolerance), $"Bar {bar}: {string.Join(",", e)} != {string.Join(",", a)}");
        }
    }
}
