using PhrFastConvert.Core;
using Xunit;

namespace PhrFastConvert.Tests;

public sealed class ConfigTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("phr config ").FullName;
    private string ConfigPath => Path.Combine(_folder, "neu", "config.json");

    public void Dispose() => Directory.Delete(_folder, true);

    private SizeConfig Load(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, text);
        var config = SizeConfig.Load(ConfigPath);
        Assert.Equal(text, File.ReadAllText(ConfigPath)); // Die Datei des Benutzers bleibt immer, wie sie ist.
        return config;
    }

    [Fact]
    public void A_missing_file_is_created_with_the_standard_values()
    {
        Assert.Equal("", SizeConfig.Load(ConfigPath).Error);
        var created = SizeConfig.Load(ConfigPath);
        Assert.Equal("", created.Error);
        Assert.Equal(SizeConfig.Standard.Sizes, created.Sizes);
    }

    [Fact]
    public void Own_sizes_and_bitrates_are_used()
    {
        var config = Load("""
            {
              // eigene Werte
              "sizes": [
                { "name": "QHD", "width": 2560, "height": 1440, "big": 30, "normal": 18, "small": 10.5 },
                { "name": "fhd", "width": 1920, "height": 1080, "big": 26, "normal": 15, "small": 9 },
              ]
            }
            """);
        Assert.Equal("", config.Error);
        var store = new PresetStore(Path.Combine(_folder, "presets.json"), config);
        store.Save([new("QHD", Quality.Small, AudioMode.Aac), new(Targets.Fhd, Quality.Big, AudioMode.Aac), new(Targets.Hd, Quality.Big, AudioMode.Aac)]);
        var presets = store.Load();
        var video = new VideoStream(0, 2560, 1440, 1, false, false, "", "");

        Assert.Equal(("QHD small", "2560x1440 Original-fps", 10.5), (presets[0].DisplayName, presets[0].Summary[0], presets[0].MbitsFor(video)));
        Assert.Equal(26, presets[1].MbitsFor(video));
        Assert.Equal(10.5, (presets[0] with { Target = Targets.Original }).MbitsFor(video));
        var args = FfmpegArguments.Convert("a", "b", presets[0], new(1, video, []), new Dictionary<int, double>());
        Assert.Contains("10500k", args);

        // HD gibt es hier nicht mehr. Das Preset bleibt erhalten und sagt, was fehlt.
        Assert.True(presets[2].SizeIsMissing);
        Assert.Equal("HD big", presets[2].DisplayName);
        Assert.Contains("fehlt", presets[2].Summary[0]);
    }

    [Theory]
    [InlineData("{ kaputt", "Zeile 1")]
    [InlineData("{\n\"sizes\": [\n{ \"name\": \"A\", \"widht\": 1920 }]}", "Zeile 3")]
    [InlineData("", "config.json")]
    [InlineData("null", "sizes")]
    [InlineData("{ \"sizes\": [] }", "sizes")]
    [InlineData("{ \"sizes\": [ null ] }", "Namen")]
    [InlineData("{ \"sizes\": [ { \"name\": \"A\", \"width\": 1921, \"height\": 1080, \"big\": 3, \"normal\": 2, \"small\": 1 } ] }", "„A“")]
    [InlineData("{ \"sizes\": [ { \"name\": \"A\", \"width\": 1920, \"height\": 1080, \"big\": 0, \"normal\": 2, \"small\": 1 } ] }", "Bitraten")]
    [InlineData("{ \"sizes\": [ { \"name\": \"Original\", \"width\": 1920, \"height\": 1080, \"big\": 3, \"normal\": 2, \"small\": 1 } ] }", "gibt es schon")]
    public void A_broken_file_gives_the_standard_values_and_a_hint(string text, string hint)
    {
        var config = Load(text);
        Assert.Contains("config.json konnte nicht gelesen werden", config.Error);
        Assert.Contains(hint, config.Error);
        Assert.Equal(SizeConfig.Standard.Sizes, config.Sizes);
    }

    [Fact]
    public async Task The_command_line_reports_a_broken_file_and_a_missing_size()
    {
        var config = Load("""{ "sizes": [ { "name": "QHD", "width": 2560, "height": 1440, "big": 30, "normal": 18, "small": 10 } ] }""");
        var output = new StringWriter();
        var messages = new StringWriter();
        var line = new CommandLine(new PresetStore(Path.Combine(_folder, "presets.json"), config), Converter.Locate(""), output, messages, false, "Hinweis");
        Assert.Equal(CommandLine.Ok, await line.RunAsync(["--list"]));
        Assert.Contains("Hinweis", messages.ToString());

        var clip = Path.Combine(_folder, "clip.mp4");
        using (var p = System.Diagnostics.Process.Start("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "testsrc2=s=64x36:d=1", clip])) p.WaitForExit();
        Assert.Equal(CommandLine.Failed, await line.RunAsync(["-p", "1", clip]));
        Assert.Contains("„FHD“ steht nicht in config.json", messages.ToString());
    }

    [Fact]
    public void Remaining_time_follows_the_measured_speed()
    {
        static TimeSpan S(double s) => TimeSpan.FromSeconds(s);
        var estimate = new TimeEstimate();
        estimate.Report(0, S(5));
        estimate.Report(0.1, S(20));            // 20 Sekunden Vorbereitung zählen nicht zum Tempo
        Assert.Equal("10 %", estimate.Describe(0.1, S(20)));
        estimate.Report(0.2, S(30));            // 10 % in 10 Sekunden
        Assert.Equal(110, estimate.Total!.Value.TotalSeconds, 3);
        Assert.Equal("20 % · noch etwa 1:20 · insgesamt etwa 1:50", estimate.Describe(0.2, S(30)));
        Assert.Equal(TimeSpan.Zero, estimate.Remaining(S(500)));
        Assert.Equal("1:01:05", TimeEstimate.Text(S(3665)));
    }
}
