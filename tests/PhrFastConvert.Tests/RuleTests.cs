using PhrFastConvert.Core;
using Xunit;

namespace PhrFastConvert.Tests;

public class RuleTests
{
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
        Assert.Equal(["Originalgröße und -fps", "small AAC"], preset.Summary);
        Assert.Equal("Originalgröße 25fps", (preset with { FrameRate = FrameRate.Fps25 }).Summary[0]);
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
    [InlineData(Preset.DefaultColor, "#FFFFFF")]
    public void Text_stays_readable_on_any_color(string color, string text) => Assert.Equal(text, HexColor.TextOn(color));

    [Fact]
    public void Button_shows_the_important_settings()
    {
        var preset = new Preset(Targets.Fhd, Quality.Small, AudioMode.Aac, FrameRate: FrameRate.Fps25);
        Assert.Equal(["1920x1080 25fps", "small AAC"], preset.Summary);
        Assert.Equal(["1280x720 Original-fps", "big Passthrough", "Denoise stark, Superscale"],
            new Preset(Targets.Hd, Quality.Big, AudioMode.Passthrough, "", Denoise.Strong, true).Summary);
    }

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
        changed[2] = new(Targets.P900, Quality.Big, AudioMode.Passthrough, "Archiv", Denoise.Light, true, "#FF8800", FrameRate.Fps50);
        store.Save(changed);
        Assert.Equal(changed, store.Load());

        // Bis v0.53 gab es fünf Presets und andere Namen für die Größen.
        File.WriteAllText(path, """[{"Target":"P900","Quality":"Big","Audio":"Aac","Name":"Alt"},{"Target":"Uhd","Quality":"Small","Audio":"Aac"}]""");
        var old = store.Load();
        Assert.Equal(6, old.Count);
        Assert.Equal(("Alt", "1600x900 Original-fps", "UHD small"), (old[0].DisplayName, old[0].Summary[0], old[1].DisplayName));
        Assert.Equal(Preset.Defaults.Skip(2), old.Skip(2));

        File.WriteAllText(path, "{ kaputt");
        Assert.Equal(Preset.Defaults, store.Load());
    }
}
