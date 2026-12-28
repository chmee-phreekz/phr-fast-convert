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
        Assert.Equal((width, height), FfmpegArguments.FitSize(Preset.VideoTargets[Target.Fhd], aspect));

    [Theory]
    [InlineData(Target.Uhd, 40, 30, 20)]
    [InlineData(Target.Fhd, 25, 14, 8)]
    [InlineData(Target.P900, 20, 12, 7)]
    [InlineData(Target.Hd, 10, 7, 5)]
    public void Bitrates_match_the_specification(Target target, int big, int normal, int small) =>
        Assert.Equal([big, normal, small],
            Enum.GetValues<Quality>().Select(q => new Preset(target, q, AudioMode.Aac).VideoMbits));

    [Fact]
    public void Output_is_named_after_slot_and_time_and_never_overwrites()
    {
        var source = Path.Combine("ordner", "Mein.Film.mov");
        var time = new DateTime(2026, 12, 28, 9, 5, 0);
        var first = Path.Combine("ordner", "Mein.Film_P1_202612280905.mp4");
        Assert.Equal(first, OutputFile.For(source, 1, false, time, _ => false));
        Assert.Equal(Path.Combine("ordner", "Mein.Film_P1_202612280905_2.mp4"), OutputFile.For(source, 1, false, time, p => p == first));
        Assert.EndsWith("_P5_202612280905.mp3", OutputFile.For(source, 5, true, time, _ => false));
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
    public void Presets_survive_saving_and_a_broken_file_gives_the_defaults()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "sub", "presets.json");
        var store = new PresetStore(path);
        Assert.Equal(Preset.Defaults, store.Load());

        var changed = Preset.Defaults.ToArray();
        changed[2] = new(Target.P900, Quality.Big, AudioMode.Passthrough, "Archiv", Denoise.Light, true, "#FF8800");
        store.Save(changed);
        Assert.Equal(changed, store.Load());

        File.WriteAllText(path, "{ kaputt");
        Assert.Equal(Preset.Defaults, store.Load());
    }
}
