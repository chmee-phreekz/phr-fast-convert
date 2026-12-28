using System.Diagnostics;
using PhrFastConvert.Cli;
using PhrFastConvert.Core;
using Xunit;

namespace PhrFastConvert.Tests;

public sealed class CommandLineTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("phr cli ").FullName;
    private readonly StringWriter _output = new(), _messages = new();
    private readonly PresetStore _store;

    public CommandLineTests()
    {
        _store = new(Path.Combine(_folder, "einstellungen", "presets.json"));
        var presets = Preset.Defaults.ToArray();
        presets[1] = new(Target.Hd, Quality.Small, AudioMode.Aac, "Mein Preset", FrameRate: FrameRate.Fps50);
        presets[2] = presets[3] with { Name = "Doppelt" };
        presets[3] = presets[3] with { Name = "Doppelt" };
        _store.Save(presets);
    }

    public void Dispose() => Directory.Delete(_folder, true);

    private Task<int> Run(params string[] args) =>
        new CommandLine(_store, Converter.Locate(""), _output, _messages, showProgress: false).RunAsync(args);

    private string Make(string name)
    {
        var path = Path.Combine(_folder, name);
        using var p = Process.Start("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "testsrc2=s=320x180:d=1:r=25", path]);
        p.WaitForExit();
        return path;
    }

    [Theory]
    [InlineData("2")]
    [InlineData("p2")]
    [InlineData("mein preset")]
    public async Task Converts_with_the_preset_saved_in_the_app(string preset)
    {
        Assert.Equal(CommandLine.Ok, await Run("--preset", preset, Make("clip.mp4")));
        var result = _output.ToString().Trim();
        Assert.Contains("clip_P2_", result);
        var video = (await Converter.Locate("")!.ProbeAsync(result)).Video!;
        Assert.Equal((1280, 720, "50/1"), (video.Width, video.Height, video.FrameRate));
    }

    [Fact]
    public async Task Wildcards_work_and_one_bad_file_does_not_stop_the_rest()
    {
        File.WriteAllText(Path.Combine(_folder, "a.mov"), "kaputt");
        Make("b.mov");
        Assert.Equal(CommandLine.Failed, await Run("-p", "2", Path.Combine(_folder, "*.mov")));
        Assert.Contains("a.mov: ", _messages.ToString());
        Assert.Contains("b_P2_", Assert.Single(_output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries)));
    }

    [Theory]
    [InlineData("clip.mov")]
    [InlineData("--preset")]
    [InlineData("--preset", "1")]
    [InlineData("--preset", "6", "clip.mov")]
    [InlineData("--preset", "Doppelt", "clip.mov")]
    [InlineData("--preset", "1", "gibtsnicht*.mov")]
    [InlineData("--quatsch", "clip.mov")]
    public async Task Wrong_calls_are_explained(params string[] args)
    {
        Assert.Equal(CommandLine.WrongUsage, await Run(args));
        Assert.Contains("--help", _messages.ToString());
        Assert.Empty(_output.ToString());
    }

    [Fact]
    public async Task Lists_presets_and_reports_missing_files()
    {
        Assert.Equal(CommandLine.Ok, await Run("--list"));
        Assert.Contains("1280x720 50fps small AAC", _output.ToString());
        Assert.Equal(CommandLine.Failed, await Run("-p", "1", "fehlt.mov"));
        Assert.Contains("nicht gefunden", _messages.ToString());
    }
}
