using PhrFastConvert.Core;
using Xunit;

namespace PhrFastConvert.Tests;

public class RuleTests
{
    [Theory]
    [InlineData(0, "0 KB")]
    [InlineData(300 * 1024, "300 KB")]
    [InlineData(1023 * 1024, "1 MB")]
    [InlineData(1536 * 1024, "1.5 MB")]
    [InlineData(585L << 20, "585 MB")]
    [InlineData(3500L << 20, "3.4 GB")]
    public void File_sizes_are_short(long bytes, string text) => Assert.Equal(text, FileSize.Text(bytes));

    [Theory]
    [InlineData(16.0 / 9, 1920, 1080)]
    [InlineData(2.39, 1920, 804)]      // breiter: Breite fest
    [InlineData(4.0 / 3, 1440, 1080)]  // schmaler: Höhe fest
    [InlineData(9.0 / 16, 608, 1080)]  // Hochformat
    public void Size_follows_the_fixed_side(double aspect, int width, int height) =>
        Assert.Equal((width, height), FfmpegArguments.FitSize(SizeConfig.Standard.Find(Targets.Fhd)!, aspect));

    [Theory]
    [InlineData(Targets.Uhd, 40, 30, 20)]
    [InlineData(Targets.Fhd, 25, 14, 8)]
    [InlineData(Targets.P900, 20, 12, 7)]
    [InlineData(Targets.Hd, 10, 7, 5)]
    public void Bitrates_match_the_specification(string target, int big, int normal, int small) =>
        Assert.Equal(new double[] { big, normal, small },
            Enum.GetValues<Quality>().Select(q => new Preset(target, q, AudioMode.Aac).MbitsFor(Video(640, 360))));

    private static VideoStream Video(int w, int h, double pixel = 1, bool rotated = false) => new(0, w, h, pixel, rotated, false, "", "");

    [Theory]
    [InlineData(1920, 1080, 1.0, false, 1920, 1080, 8)]
    [InlineData(1920, 804, 1.0, false, 1920, 804, 8)]
    [InlineData(1440, 1080, 1.0, false, 1440, 1080, 8)]
    [InlineData(1920, 1080, 1.0, true, 1080, 1920, 8)]    // Hochformat vom Handy
    [InlineData(4096, 2160, 1.0, false, 4096, 2160, 20)]
    [InlineData(1600, 900, 1.0, false, 1600, 900, 7)]
    [InlineData(720, 576, 64 / 45.0, false, 1024, 576, 5)] // Pixel werden 1:1
    [InlineData(641, 361, 1.0, false, 640, 360, 5)]        // H.264 braucht gerade Werte
    public void Original_keeps_the_size_and_takes_the_nearest_bitrate(int w, int h, double pixel, bool rotated, int width, int height, double mbits)
    {
        var preset = new Preset(Targets.Original, Quality.Small, AudioMode.Aac, Superscale: true);
        var video = Video(w, h, pixel, rotated);
        Assert.Equal((width, height), FfmpegArguments.OutputSize(preset, video));
        Assert.Equal(mbits, preset.MbitsFor(video));
        Assert.Null(Superscaler.ScaleFor(preset, video));
    }

    [Fact]
    public void Original_is_readable_on_the_button()
    {
        var preset = new Preset(Targets.Original, Quality.Small, AudioMode.Aac, Superscale: true);
        Assert.Equal("Original small", preset.DisplayName);
        Assert.Equal(["Original size and fps", "5–20 Mbit/s AAC"], preset.Summary);
        Assert.Equal("Original@25p", (preset with { FrameRate = FrameRate.Fps25 }).Summary[0]);
        Assert.Equal("5–20 Mbit/s", preset.MbitsText);
    }

    [Fact]
    public void Output_is_named_after_slot_and_time_and_never_overwrites()
    {
        var source = Path.Combine("ordner", "Mein.Film.mov");
        var time = new DateTime(2026, 12, 28, 9, 5, 0);
        var first = Path.Combine("ordner", "Mein.Film_P1_202612280905.mp4");
        Assert.Equal(first, OutputFile.For(source, 1, ".mp4", time, _ => false));
        Assert.Equal(Path.Combine("ordner", "Mein.Film_P1_202612280905_2.mp4"), OutputFile.For(source, 1, ".mp4", time, p => p == first));
        Assert.EndsWith("_P5_202612280905.mp3", OutputFile.For(source, 5, ".mp3", time, _ => false));
    }

    [Theory]
    [InlineData("#ff8800", "#FF8800")]
    [InlineData("  FF8800 ", "#FF8800")]
    [InlineData("#f80", "#FF8800")]
    [InlineData("#ff88", null)]
    [InlineData("orange", null)]
    [InlineData("", null)]
    public void Hex_colors_are_read_as_pasted(string text, string? expected) =>
        Assert.Equal(expected, HexColor.TryNormalize(text, out var hex) ? hex : null);

    [Theory]
    [InlineData("#FFE000", "#000000")]
    [InlineData("#1030A0", "#FFFFFF")]
    [InlineData("#5B6EE1", "#FFFFFF")]
    [InlineData(Preset.DefaultColor, "#FFFFFF")]
    public void Text_stays_readable_on_any_color(string color, string text) => Assert.Equal(text, HexColor.TextOn(color));

    [Theory]
    [InlineData("#FFFFFF", "#737373")]
    [InlineData("#1030A0", "#1030A0")]
    [InlineData("#000000", "#000000")]
    public void Progress_color_is_dark_enough_for_white_text(string color, string expected) => Assert.Equal(expected, HexColor.UnderWhiteText(color));

    [Fact]
    public void Button_shows_real_values_while_a_file_is_running()
    {
        var file = new MediaInfo(1, new(0, 1920, 1080, 1, false, false, "", "", FrameRate: "30000/1001"), []);
        Assert.Equal(["1280x720@29.97p", "5 Mbit/s AAC"], new Preset(Targets.Hd, Quality.Small, AudioMode.Aac).SummaryFor(file));
        Assert.Equal(["1280x720@24p", "5 Mbit/s AAC"], new Preset(Targets.Hd, Quality.Small, AudioMode.Aac, FrameRate: FrameRate.Fps24).SummaryFor(file));
        Assert.Equal(["1920x1080@29.97p", "8 Mbit/s AAC"], new Preset(Targets.Original, Quality.Small, AudioMode.Aac).SummaryFor(file));
        Assert.Equal("1280x720@orig", new Preset(Targets.Hd, Quality.Small, AudioMode.Aac).SummaryFor(file with { IsImage = true })[0]);
    }

    [Fact]
    public void Audio_only_shows_its_format()
    {
        var preset = new Preset(Targets.AudioOnly, Quality.Normal, AudioMode.Aac);
        Assert.Equal(("Audio MP3", "MP3 192 kbit/s"), (preset.DisplayName, preset.Summary[0]));
        preset = preset with { AudioFormat = AudioFormat.Opus };
        Assert.Equal(("Audio Opus", "Opus 160 kbit/s"), (preset.DisplayName, preset.Summary[0]));
    }

    [Fact]
    public void Button_shows_the_important_settings()
    {
        var preset = new Preset(Targets.Fhd, Quality.Small, AudioMode.Aac, FrameRate: FrameRate.Fps25);
        Assert.Equal(["1920x1080@25p", "8 Mbit/s AAC"], preset.Summary);
        Assert.Equal(["1280x720@orig", "10 Mbit/s Passthrough", "GPU, Denoise strong, Superscale, Sharpen light"],
            new Preset(Targets.Hd, Quality.Big, AudioMode.Passthrough, "", Denoise.Strong, true, Sharpen: Sharpen.Light, Encoder: VideoEncoder.Gpu).Summary);
    }

    [Theory]
    [InlineData("1000/1", 0.04, 200, "25/1")]        // FLV mit falscher Angabe
    [InlineData("1000/1", 0.0333667, 200, "30000/1001")]
    [InlineData("120/1", 0.0083, 200, "120/1")]      // echte hohe Bildrate
    [InlineData("1000/1", 0, 0, "25/1")]             // nicht messbar
    [InlineData("120/1", 0, 0, "120/1")]
    public void Doubtful_frame_rate_is_measured(string reported, double step, int count, string expected)
    {
        var info = new MediaInfo(60, new(0, 320, 240, 1, false, false, "", "", FrameRate: reported) { RateIsDoubtful = true }, []);
        // FLV kennt nur ganze Millisekunden.
        var times = Enumerable.Range(0, count).Select(i => (Math.Round(i * step, 3)).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("N/A");
        Assert.Equal(expected, info.WithMeasuredRate(times).Video!.FrameRate);
    }

    [Theory]
    [InlineData("smpte2084", VideoCodec.X264, "HDR → SDR")]
    [InlineData("arib-std-b67", VideoCodec.X265, "HDR → SDR")]
    [InlineData("smpte2084", VideoCodec.X265TenBit, "HDR")]
    [InlineData("bt709", VideoCodec.X265TenBit, "SDR")]
    [InlineData("", VideoCodec.X264, "SDR")]
    public void Progress_area_tells_whether_hdr_is_converted(string transfer, VideoCodec codec, string expected)
    {
        var info = new MediaInfo(1, new(0, 1920, 1080, 1, false, false, "", transfer), []);
        Assert.Equal(expected, SourceSummary.Of(info, Preset.Defaults[0] with { Codec = codec }).Range);
    }

    [Theory]
    [InlineData("NVENC · Vulkan · DX12", true)]
    [InlineData("NVENC · AMF · OpenCL · DX12", true)]
    [InlineData("AMF · QSV", false)]
    [InlineData("CPU only", false)]
    public void Hardware_is_shown_with_short_labels(string label, bool superscale)
    {
        var hardware = Hardware.Parse(label);
        Assert.Equal((label, superscale), (hardware.Label, hardware.DirectX12));
    }

    // Sebastians Laptops und ein Rechner ohne Grafikkarte. Die eingebaute Karte steht oft an erster Stelle.
    [Theory]
    [InlineData("RTX 3060 Laptop, old Radeon, no Vulkan",
        "", "0.0: AMD Accelerated Parallel Processing / gfx90c|1.0: NVIDIA CUDA / NVIDIA GeForce RTX 3060 Laptop GPU",
        "opencl=gpu:1.0 opencl=gpu:0.0")]
    [InlineData("RTX 3060 Laptop, old Radeon, Vulkan only on the RTX",
        "0: NVIDIA GeForce RTX 3060 Laptop GPU (discrete) (0x2520)", "0.0: AMD Accelerated Parallel Processing / AMD Radeon(TM) Graphics",
        "vulkan=gpu:0 opencl=gpu:0.0")]
    [InlineData("RTX 5070 Laptop, Radeon 880M",
        "0: AMD Radeon(TM) 880M Graphics (integrated) (0x150e)|1: NVIDIA GeForce RTX 5070 Laptop GPU (discrete) (0x2d18)",
        "0.0: AMD Accelerated Parallel Processing / AMD Radeon(TM) 880M Graphics|1.0: NVIDIA CUDA / NVIDIA GeForce RTX 5070 Laptop GPU",
        "vulkan=gpu:1 opencl=gpu:1.0 vulkan=gpu:0 opencl=gpu:0.0")]
    [InlineData("CPU only",
        "0: llvmpipe (LLVM 20.1.2, 256 bits) (software) (0x0)", "0.0: Portable Computing Language / cpu-znver3-AMD Ryzen 5 5600H", "")]
    [InlineData("Nothing at all", "", "", "")]
    public void The_strongest_graphics_card_is_tried_first(string computer, string vulkan, string openCl, string expected)
    {
        static string Log(string api, string lines) => $"[{api} @ 000001] GPU listing:\r\n"
            + string.Concat(lines.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(l => $"[{api} @ 000001]     {l}\r\n"))
            + $"[{api} @ 000001] Device 0 selected: something (integrated) (0x1)\r\n";
        var found = string.Join(" ", GpuDevice.Rank(Log("Vulkan", vulkan), Log("OpenCL", openCl)).Select(d => d.Argument));
        Assert.True(expected == found, $"{computer}: {found}");
    }

    [Fact]
    public void Codec_is_readable_on_the_button()
    {
        var preset = Preset.Defaults[0] with { Codec = VideoCodec.X265TenBit };
        Assert.Equal("x265 10-bit", preset.Summary[2]);
        Assert.Equal("GPU x265 10-bit", (preset with { Encoder = VideoEncoder.Gpu }).Summary[2]);
        Assert.Equal(2, Preset.Defaults[0].Summary.Count);
    }

    [Fact]
    public void Source_is_summarised_for_the_progress_area()
    {
        var video = new VideoStream(0, 1920, 1080, 1, true, false, "", "", FrameRate: "30000/1001") { Codec = "h264" };
        Assert.Equal(new("1080x1920", "29.97", "H.264", "2× PCM, AAC", "SDR"),
            SourceSummary.Of(new(1, video, [new(1, "pcm_s16le", 48000), new(2, "pcm_s24le", 48000), new(3, "aac", 48000)])));
        Assert.Equal(SourceSummary.Unknown with { AudioCodec = "MP3" }, SourceSummary.Of(new(1, null, [new(0, "mp3", 44100)])));
    }

    [Fact]
    public void Threads_are_assigned_to_decode_calculate_and_encode()
    {
        (string, double)[] threads = [("dmx0:mov", 1), ("dec0:0:h264", 1), ("av:h264:df0", 2), ("vf#0:0", 1), ("enc0:0:libx264", 2), ("", 1), ("", 1), ("", 10)];
        Assert.Equal([4, 3, 12], StageMeter.Split(threads, StageMeter.Role.Both, 2));
        Assert.Equal([4, 15, 0], StageMeter.Split(threads, StageMeter.Role.Decoder, 2));
        Assert.Equal([0, 3, 16], StageMeter.Split(threads, StageMeter.Role.Encoder, 2));
    }

    [Theory]
    [InlineData("[Parsed_bench_6 @ 0x7fee9c002180] [info] t:0.098035 avg:0.093386 max:0.098035 min:0.088738", 0.098035)]
    [InlineData("[info]     encoder         : Lavf62.12.104", null)]
    public void Denoise_time_on_the_gpu_is_read(string line, double? seconds) => Assert.Equal(seconds, StageMeter.BenchSeconds(line));

    [Theory]
    [InlineData("2987/100", "30000/1001")]
    [InlineData("4950/100", "50/1")]
    [InlineData("43/1", "43/1")]
    public void Average_rates_snap_to_common_ones(string average, string expected) => Assert.Equal(expected, FrameRates.Snap(average));

    [Theory]
    [InlineData(FrameRate.Fps50, false, "25/1")]   // Verdoppeln erst nach dem Vergrößern
    [InlineData(FrameRate.Fps50, true, "50/1")]    // Halbbilder liefern echte 50 Bilder
    [InlineData(FrameRate.Fps24, false, "24/1")]
    [InlineData(FrameRate.Original, true, "25/1")]
    public void Superscaling_never_computes_extra_frames(FrameRate rate, bool interlaced, string expected) =>
        Assert.Equal(expected, FfmpegArguments.SuperscaleRate(Preset.Defaults[0] with { FrameRate = rate },
            new(0, 640, 480, 1, false, interlaced, "", "")));

    [Fact]
    public void Presets_survive_saving_and_a_broken_file_gives_the_defaults()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "sub", "presets.json");
        var store = new PresetStore(path);
        Assert.Equal(Preset.Defaults, store.Load());

        var changed = Preset.Defaults.ToArray();
        changed[1] = new(Targets.Original, Quality.Small, AudioMode.Aac);
        changed[2] = new(Targets.P900, Quality.Big, AudioMode.Passthrough, "Archiv", Denoise.Strong, true, "#FF8800", FrameRate.Fps50);
        store.Save(changed);
        Assert.Equal(changed, store.Load());

        // Bis v0.53 gab es fünf Presets und andere Namen für die Größen.
        File.WriteAllText(path, """[{"Target":"P900","Quality":"Big","Audio":"Aac","Name":"Alt"},{"Target":"Uhd","Quality":"Small","Audio":"Aac"}]""");
        var old = store.Load();
        Assert.Equal(6, old.Count);
        Assert.Equal(("Alt", "1600x900@orig", "UHD small"), (old[0].DisplayName, old[0].Summary[0], old[1].DisplayName));
        Assert.Equal(Preset.Defaults.Skip(2), old.Skip(2));

        // Bis v0.63 gab es beim Denoising die Stufe „Light“.
        File.WriteAllText(path, """[{"Target":"UHD","Quality":"Small","Audio":"Aac","Name":"Alt","Denoise":"Light","Sharpen":"Light"}]""");
        Assert.Equal(("Alt", Denoise.Fast, Sharpen.Light), (store.Load()[0].Name, store.Load()[0].Denoise, store.Load()[0].Sharpen));

        File.WriteAllText(path, "{ kaputt");
        Assert.Equal(Preset.Defaults, store.Load());
    }
}
