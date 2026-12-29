using System.Diagnostics;
using PhrFastConvert.Core;
using Xunit;
using Xunit.Abstractions;

namespace PhrFastConvert.Tests;

/// <summary>Konvertiert echte, von FFmpeg erzeugte Dateien. FFmpeg muss im PATH liegen.</summary>
public sealed class ConversionTests(ITestOutputHelper log) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("phr ä%d ").FullName;
    private readonly Converter _converter = Converter.Locate("") ?? throw new InvalidOperationException("FFmpeg fehlt im PATH");

    public void Dispose() => Directory.Delete(_folder, true);

    private string Make(string name, string arguments)
    {
        var path = Path.Combine(_folder, name);
        var start = new ProcessStartInfo("ffmpeg") { UseShellExecute = false };
        foreach (var a in ("-v error -y " + arguments).Split(' ')) start.ArgumentList.Add(a);
        start.ArgumentList.Add("file:" + path);
        using var p = Process.Start(start)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return path;
    }

    private const string Tone = "-f lavfi -i sine=440:d=1:r=48000";
    private static string Picture(string size) => $"-f lavfi -i testsrc2=s={size}:d=1:r=25";

    private async Task<(MediaInfo Info, double[] Peaks, string Path)> Run(string source, Preset preset)
    {
        var path = await _converter.ConvertAsync(source, 1, preset);
        Assert.Equal(_folder, Path.GetDirectoryName(path));
        Assert.Empty(Directory.GetFiles(_folder, "*.part"));
        var info = await _converter.ProbeAsync(path);
        var peaks = new List<double>();
        foreach (var a in info.Audio) peaks.Add(await _converter.MeasurePeakAsync(path, a));
        return (info, peaks.ToArray(), path);
    }

    [Fact]
    public async Task Prores_with_two_quiet_pcm_tracks_becomes_normalised_mp4()
    {
        var source = Make("Interview.mov", $"{Picture("640x360")} {Tone} -map 0 -map 1 -map 1 -c:v prores_ks -c:a pcm_s16le -filter:a:1 volume=-20dB");
        var (info, peaks, path) = await Run(source, new(Targets.Hd, Quality.Small, AudioMode.Aac));
        Assert.Equal(".mp4", Path.GetExtension(path));
        Assert.Equal((1280, 720, 1.0), (info.Video!.Width, info.Video.Height, info.Video.PixelAspect));
        Assert.Equal("bt709", info.Video.Matrix);
        Assert.Equal(["aac", "aac"], info.Audio.Select(a => a.Codec));
        Assert.All(peaks, p => Assert.InRange(p, -3.7, -2.3));
    }

    [Fact]
    public async Task Anamorphic_source_gets_square_pixels()
    {
        var source = Make("dv.mkv", $"{Picture("720x576")} -vf setsar=64/45 -c:v mpeg4");
        var (info, _, _) = await Run(source, new(Targets.Hd, Quality.Small, AudioMode.Aac));
        Assert.Equal((1280, 720, 1.0), (info.Video!.Width, info.Video.Height, info.Video.PixelAspect));
    }

    [Theory]
    [InlineData("640x272", "", 640, 272)]
    [InlineData("720x576", "-vf setsar=64/45", 1024, 576)]
    public async Task Original_size_stays_and_pixels_become_square(string size, string filter, int width, int height)
    {
        var source = Make("original.mkv", $"{Picture(size)} {filter} -c:v mpeg4".Replace("  ", " "));
        var (info, _, _) = await Run(source, new(Targets.Original, Quality.Small, AudioMode.Aac));
        Assert.Equal((width, height, 1.0), (info.Video!.Width, info.Video.Height, info.Video.PixelAspect));
    }

    [Theory]
    [InlineData(AudioFormat.Mp3, ".mp3", "mp3", 192)]
    [InlineData(AudioFormat.Aac, ".m4a", "aac", 192)]
    [InlineData(AudioFormat.Opus, ".opus", "opus", 160)]
    public async Task Audio_only_writes_the_chosen_format(AudioFormat format, string extension, string codec, int kbits)
    {
        // Ton mit Rauschen, damit der Encoder die Bitrate auch braucht. 44,1 kHz gibt es bei Opus nicht.
        var source = Make("Clip.mov", "-f lavfi -i testsrc2=s=320x180:d=4 -f lavfi -i aevalsrc=0.4*sin(440*2*PI*t)+0.04*random(0):d=4:s=44100 -c:v mpeg4 -c:a pcm_s16le");
        var (info, peaks, path) = await Run(source, new(Targets.AudioOnly, Quality.Normal, AudioMode.Passthrough, AudioFormat: format));
        Assert.Equal(extension, Path.GetExtension(path));
        Assert.Null(info.Video);
        Assert.Equal(codec, Assert.Single(info.Audio).Codec);
        Assert.InRange(peaks[0], -5, -1);
        Assert.InRange(new FileInfo(path).Length * 8 / 1000.0 / info.DurationSeconds, kbits * 0.75, kbits * 1.25);
    }

    [Fact]
    public async Task Wrong_frame_rate_in_flv_is_corrected()
    {
        var source = Make("alt.flv", "-f lavfi -i testsrc2=s=320x240:d=2:r=25 -c:v flv1");
        var bytes = File.ReadAllBytes(source);
        var value = bytes.AsSpan().IndexOf("framerate"u8) + 10;
        System.Buffers.Binary.BinaryPrimitives.WriteDoubleBigEndian(bytes.AsSpan(value), 1000);
        File.WriteAllBytes(source, bytes);

        var (info, _, _) = await Run(source, new(Targets.Hd, Quality.Small, AudioMode.Aac));
        Assert.Equal("25/1", info.Video!.FrameRate);
    }

    [Fact]
    public async Task High_frame_rate_is_kept()
    {
        var source = Make("schnell.mp4", "-f lavfi -i testsrc2=s=320x180:d=1:r=120 -c:v mpeg4");
        Assert.Equal("120/1", (await _converter.ProbeAsync(source)).Video!.FrameRate);
    }

    [Fact]
    public async Task Stage_shares_are_measured_while_converting()
    {
        var source = Make("lang.mp4", "-f lavfi -i testsrc2=s=1920x1080:d=12:r=25 -c:v libx264 -preset ultrafast");
        var meter = new StageMeter();
        Assert.Null(meter.Sample());
        var work = Task.Run(() => _converter.ConvertAsync(source, 1, new(Targets.Hd, Quality.Small, AudioMode.Aac), meter: meter));
        var shares = new List<StageShares>();
        var cost = new Stopwatch();
        // Eigener Thread wie in der App: Die des Thread-Pools warten unter Windows oft auf Ausgaben von FFmpeg.
        await Task.Factory.StartNew(() =>
        {
            while (!work.IsCompleted)
            {
                Thread.Sleep(200);
                cost.Start();
                if (meter.Sample() is { } s) shares.Add(s);
                cost.Stop();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await work;
        log.WriteLine($"Messung: {shares.Count} mal, je {cost.Elapsed.TotalMilliseconds / shares.Count:0.0} ms, D/C/E: "
            + string.Join(", ", shares.Select(s => $"{s.Decode:0.00}/{s.Calculate:0.00}/{s.Encode:0.00}")));
        Assert.All(shares, s => Assert.Equal(1, s.Decode + s.Calculate + s.Encode, 6));
        // Eine Stufe bei null hieße, dass die Namen der Threads nicht mehr stimmen. Das meiste rechnet hier x264.
        var middle = shares[shares.Count / 2];
        Assert.True(middle is { Decode: > 0.01, Calculate: > 0.01, Encode: > 0.5 }, middle.ToString());
    }

    // Drei Sekunden: erst 30, dann 10 Bilder pro Sekunde. Die Zeitstempel sind also ungleichmäßig.
    private string MakeVariable() => Make("vfr.mkv",
        "-f lavfi -i testsrc2=s=320x180:d=3:r=30 -vf select='lt(t,1)+not(mod(n,3))' -fps_mode vfr -c:v mpeg4");

    [Theory]
    [InlineData(FrameRate.Original)]
    [InlineData(FrameRate.Fps25)]
    [InlineData(FrameRate.Fps5994)]
    public async Task Output_always_has_a_constant_frame_rate(FrameRate rate)
    {
        var source = MakeVariable();
        var video = (await _converter.ProbeAsync(source)).Video!;
        var (info, _, path) = await Run(source, new(Targets.Hd, Quality.Small, AudioMode.Aac, FrameRate: rate));

        var expected = FrameRates.Value(FrameRates.Target(rate, video));
        Assert.Equal(expected, FrameRates.Value(info.Video!.FrameRate), 2);
        Assert.InRange(info.DurationSeconds, 2.9, 3.2);

        var start = new ProcessStartInfo("ffprobe") { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var a in "-v error -select_streams v -show_entries packet=pts_time -of csv=p=0".Split(' ')) start.ArgumentList.Add(a);
        start.ArgumentList.Add("file:" + path);
        using var p = Process.Start(start)!;
        var times = p.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => double.Parse(t.Trim().TrimEnd(','), System.Globalization.CultureInfo.InvariantCulture)).Order().ToArray();
        Assert.All(times.Zip(times.Skip(1), (a, b) => b - a), gap => Assert.Equal(1 / expected, gap, 3));
    }

    [Fact]
    public async Task Passthrough_leaves_aac_untouched_and_replaces_pcm()
    {
        var preset = new Preset(Targets.Hd, Quality.Small, AudioMode.Passthrough);
        var quiet = Make("a.mp4", $"{Picture("320x180")} {Tone} -af volume=-20dB -c:a aac");
        var before = await _converter.MeasurePeakAsync(quiet, (await _converter.ProbeAsync(quiet)).Audio[0]);
        var copied = await Run(quiet, preset);
        Assert.Equal(before, copied.Peaks[0], 2);

        var pcm = await Run(Make("b.mov", $"{Picture("320x180")} {Tone} -c:v mpeg4 -c:a pcm_s16le"), preset);
        Assert.Equal("aac", pcm.Info.Audio[0].Codec);
        Assert.InRange(pcm.Peaks[0], -3.7, -2.3);
    }

    [Theory]
    [InlineData("ton.wav", "-ar 96000 -c:a pcm_s24le")]
    [InlineData("ton.mp3", "-c:a libmp3lame")]
    public async Task Audio_file_becomes_normalised_mp3_with_any_preset(string name, string codec)
    {
        var (info, peaks, path) = await Run(Make(name, $"{Tone} {codec}"), Preset.Defaults[0]);
        Assert.Equal(".mp3", Path.GetExtension(path));
        Assert.Null(info.Video);
        Assert.Equal("mp3", info.Audio[0].Codec);
        Assert.InRange(peaks[0], -3.7, -2.3);
    }

    [Fact]
    public async Task Other_files_are_rejected_without_leaving_anything_behind()
    {
        var text = Path.Combine(_folder, "notiz.txt");
        File.WriteAllText(text, "kein Video");
        await Assert.ThrowsAsync<ConversionException>(() => _converter.ConvertAsync(text, 1, Preset.Defaults[0]));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Cancelling_stops_ffmpeg_and_removes_the_partial_file()
    {
        var source = Make("lang.mp4", "-f lavfi -i testsrc2=s=640x360:d=60:r=25 -preset ultrafast");
        using var cancel = new CancellationTokenSource();
        var progress = new ImmediateProgress(_ => cancel.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _converter.ConvertAsync(source, 1, new(Targets.Uhd, Quality.Big, AudioMode.Aac), progress, cancel.Token));
        Assert.Equal([source], Directory.GetFiles(_folder));
    }

    private sealed class ImmediateProgress(Action<double> action) : IProgress<double>
    {
        public void Report(double value) => action(value);
    }
}
