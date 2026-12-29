using System.Diagnostics;
using PhrFastConvert.Core;
using Xunit;

namespace PhrFastConvert.Tests;

public sealed class ImageTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("phr bild %d ").FullName;
    private readonly Converter _converter = Locate();
    private static readonly Preset Hd = new(Targets.Hd, Quality.Small, AudioMode.Aac, Denoise: Denoise.Strong);

    public void Dispose() => Directory.Delete(_folder, true);

    private static Converter Locate()
    {
        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        var folder = Environment.GetEnvironmentVariable("PATH")!.Split(Path.PathSeparator).First(f => File.Exists(Path.Combine(f, "ffmpeg" + suffix)));
        return new(Path.Combine(folder, "ffmpeg" + suffix), Path.Combine(folder, "ffprobe" + suffix)) { AllowSuperscalingOnCpu = true };
    }

    private static byte[] Ffmpeg(byte[]? input, params string[] args)
    {
        var start = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
        foreach (var a in (string[])["-v", "error", "-y", .. args]) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        if (input is not null) p.StandardInput.BaseStream.Write(input);
        p.StandardInput.Close();
        var output = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(output);
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return output.ToArray();
    }

    /// <summary>Schreibt rohe RGBA-Punkte als Datei.</summary>
    private string Write(string name, int w, int h, Func<int, int, (int R, int G, int B, int A)> pixel, params string[] codec)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var (r, g, b, a) = pixel(i % w, i / w);
            (data[i * 4], data[i * 4 + 1], data[i * 4 + 2], data[i * 4 + 3]) = ((byte)r, (byte)g, (byte)b, (byte)a);
        }
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, Ffmpeg(data, ["-f", "rawvideo", "-pix_fmt", "rgba", "-s", $"{w}x{h}", "-i", "pipe:0", .. codec, "pipe:1"]));
        return path;
    }

    private static readonly string[] Png = ["-c:v", "png", "-f", "image2pipe"];

    private async Task<(VideoStream Info, byte[] Rgba, string Path)> Run(string source, Preset preset)
    {
        var path = await _converter.ConvertAsync(source, 3, preset);
        Assert.Equal(_folder, Path.GetDirectoryName(path));
        Assert.Matches(@"_P3_\d{12}\.png$", path);
        Assert.Empty(Directory.GetFiles(_folder, "*.part"));
        var bytes = File.ReadAllBytes(path);
        var plain = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllBytes(plain, bytes);
        try { return ((await _converter.ProbeAsync(plain)).Video!, Ffmpeg(bytes, "-f", "png_pipe", "-i", "pipe:0", "-pix_fmt", "rgba", "-f", "rawvideo", "pipe:1"), path); }
        finally { File.Delete(plain); }
    }

    [Fact]
    public async Task Sharpening_steepens_edges_only_when_switched_on()
    {
        // Weicher Übergang von dunkel nach hell über acht Punkte.
        string Source(Sharpen level) => Write($"weich {level}.png", 64, 32, (x, _) => { var v = (int)(60 + 120 * Math.Clamp((x - 28) / 8.0, 0, 1)); return (v, v, v, 255); }, Png);
        var preset = new Preset(Targets.Original, Quality.Small, AudioMode.Aac);
        async Task<int> Steepest(Sharpen level)
        {
            var (_, rgba, _) = await Run(Source(level), preset with { Sharpen = level });
            return Enumerable.Range(16 * 64, 63).Max(i => Math.Abs(rgba[(i + 1) * 4] - rgba[i * 4]));
        }
        var (off, light, medium) = (await Steepest(Sharpen.Off), await Steepest(Sharpen.Light), await Steepest(Sharpen.Medium));
        Assert.Equal(15, off);
        Assert.True(off < light && light < medium, $"{off} {light} {medium}");
    }

    [Theory]
    [InlineData("rgba")]
    [InlineData("rgba64be")]
    public async Task Sharpening_keeps_transparency_and_adds_no_fringes(string format)
    {
        string Source(string name) => Write(name, 80, 80, (x, y) =>
        {
            var alpha = (int)(255 * Math.Clamp(30.5 - Math.Sqrt((x - 40) * (x - 40) + (y - 40) * (y - 40)), 0, 1));
            return (alpha > 0 ? 210 : 0, alpha > 0 ? 90 : 0, alpha > 0 ? 40 : 0, alpha);
        }, ["-pix_fmt", format, .. Png]);
        var preset = new Preset(Targets.Original, Quality.Small, AudioMode.Aac);
        var (_, plain, _) = await Run(Source("a.png"), preset);
        var (info, sharp, _) = await Run(Source("b.png"), preset with { Sharpen = Sharpen.Medium });
        Assert.Equal(format, info.PixelFormat);
        for (var i = 0; i < plain.Length; i += 4)
        {
            Assert.Equal(plain[i + 3], sharp[i + 3]);
            if (plain[i + 3] == 0) continue;
            for (var c = 0; c < 3; c++) Assert.InRange(sharp[i + c] - plain[i + c], -2, 2);
        }
    }

    [Theory]
    [InlineData(320, 180, 1280, 720)]
    [InlineData(400, 100, 1280, 320)]
    [InlineData(100, 200, 360, 720)]
    [InlineData(2560, 1440, 1280, 720)]
    public async Task Size_rules_are_those_of_video_and_colours_stay_exact(int w, int h, int width, int height)
    {
        var (info, rgba, _) = await Run(Write("a.png", w, h, (_, _) => (55, 161, 197, 255), Png), Hd);
        Assert.Equal((width, height, 1.0, "rgb24"), (info.Width, info.Height, info.PixelAspect, info.PixelFormat));
        for (var i = 0; i < rgba.Length; i += 4) Assert.Equal((55, 161, 197, 255), (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]));
    }

    [Fact]
    public async Task Original_size_keeps_every_pixel()
    {
        static (int, int, int, int) Pattern(int x, int y) => (x * 7 % 256, y * 11 % 256, (x + y) * 5 % 256, 255 - x % 200);
        var (info, rgba, _) = await Run(Write("muster.png", 161, 91, Pattern, Png), Hd with { Target = Targets.Original, Superscale = true });
        Assert.Equal((161, 91, "rgba"), (info.Width, info.Height, info.PixelFormat));
        for (var i = 0; i < 161 * 91; i++)
            Assert.Equal(Pattern(i % 161, i / 161), (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]));
    }

    // Roter Kreis mit weicher Kante. Die durchsichtigen Stellen tragen unsichtbar Grün.
    private static (int, int, int, int) Circle(int x, int y)
    {
        var alpha = (int)Math.Clamp((30 - Math.Sqrt(Math.Pow(x - 80, 2) + Math.Pow(y - 45, 2))) * 100, 0, 255);
        return alpha == 0 ? (0, 255, 0, 0) : (255, 0, 0, alpha);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Transparency_is_kept_without_coloured_fringes(bool superscale)
    {
        var (info, rgba, _) = await Run(Write("kreis.png", 160, 90, Circle, Png), Hd with { Superscale = superscale });
        Assert.Equal((1280, 720, "rgba"), (info.Width, info.Height, info.PixelFormat));
        (int R, int G, int B, int A) At(int x, int y) { var i = (y * 1280 + x) * 4; return (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]); }
        Assert.InRange(At(640, 360).A, 250, 255);
        Assert.InRange(At(20, 20).A, 0, 3);
        var soft = 0;
        for (var i = 0; i < rgba.Length; i += 4)
        {
            if (rgba[i + 3] is > 10 and < 245) soft++;
            if (rgba[i + 3] > 10) Assert.True(rgba[i] > 215 && rgba[i + 1] < 40, $"Saum: {rgba[i]},{rgba[i + 1]},{rgba[i + 2]},{rgba[i + 3]}");
        }
        Assert.InRange(soft, 100, 40000);
    }

    [Fact]
    public async Task Half_transparent_areas_keep_their_value()
    {
        var (_, rgba, _) = await Run(Write("halb.png", 64, 36, (_, _) => (200, 100, 50, 128), Png), Hd);
        for (var i = 0; i < rgba.Length; i += 4) Assert.Equal((200, 100, 50, 128), (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]));
    }

    [Fact]
    public async Task Sixteen_bit_stays_sixteen_bit()
    {
        var (info, _, _) = await Run(Write("tief.png", 64, 36, (x, _) => (x, 9, 9, 128), ["-pix_fmt", "rgba64be", .. Png]), Hd);
        Assert.Equal("rgba64be", info.PixelFormat);
    }

    [Fact]
    public async Task Phone_photos_are_turned_upright_once()
    {
        var path = Write("foto.jpg", 200, 100, (x, _) => x < 100 ? (255, 0, 0, 255) : (0, 0, 255, 255), "-c:v", "mjpeg", "-pix_fmt", "yuvj444p", "-q:v", "2", "-f", "image2pipe");
        var jpeg = File.ReadAllBytes(path);
        // EXIF-Angabe "Orientation = 6": Zum Ansehen um 90 Grad im Uhrzeigersinn drehen.
        byte[] exif = [0xFF, 0xE1, 0, 34, .. "Exif\0\0MM\0*\0\0\0\x08\0\x01\x01\x12\0\x03\0\0\0\x01\0\x06\0\0\0\0\0\0"u8];
        File.WriteAllBytes(path, [.. jpeg[..2], .. exif, .. jpeg[2..]]);

        var (info, rgba, _) = await Run(path, Hd);
        Assert.Equal((360, 720, false), (info.Width, info.Height, info.Rotated));
        Assert.True(rgba[(100 * 360 + 180) * 4] > 200, "Oben muss Rot sein");
        Assert.True(rgba[(600 * 360 + 180) * 4 + 2] > 200, "Unten muss Blau sein");
    }

    [Fact]
    public async Task Colour_profile_is_kept()
    {
        var path = Write("profil.png", 64, 36, (_, _) => (10, 200, 30, 255), Png);
        var png = File.ReadAllBytes(path);
        var icc = new byte[132];
        icc[3] = 132;
        "mntrRGB XYZ "u8.CopyTo(icc.AsSpan(12));
        "acsp"u8.CopyTo(icc.AsSpan(36));
        var packed = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Compress, true)) z.Write(icc);
        byte[] body = [.. "iCCPTest\0\0"u8, .. packed.ToArray()];
        byte[] chunk = [0, 0, 0, (byte)(body.Length - 4), .. body, .. Crc(body)];
        File.WriteAllBytes(path, [.. png[..33], .. chunk, .. png[33..]]);

        var (_, _, result) = await Run(path, Hd);
        Assert.NotEmpty(StillImage.ColorProfileChunk(File.ReadAllBytes(result)));
    }

    private static byte[] Crc(byte[] data)
    {
        var crc = 0xFFFFFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) == 1 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        crc = ~crc;
        return [(byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc];
    }

    [Fact]
    public async Task Single_gif_is_an_image_and_animated_gif_a_video()
    {
        var still = Path.Combine(_folder, "still.gif");
        File.WriteAllBytes(still, Ffmpeg(null, "-f", "lavfi", "-i", "testsrc2=s=64x36", "-frames:v", "1", "-f", "gif", "pipe:1"));
        await Run(still, Hd);
        var moving = Path.Combine(_folder, "film.gif");
        File.WriteAllBytes(moving, Ffmpeg(null, "-f", "lavfi", "-i", "testsrc2=s=64x36:r=10", "-frames:v", "5", "-f", "gif", "pipe:1"));
        Assert.EndsWith(".mp4", await _converter.ConvertAsync(moving, 1, Hd with { Denoise = Denoise.Off }));
    }

    [Fact]
    public async Task Audio_preset_explains_why_images_do_not_work()
    {
        var path = Write("a.png", 64, 36, (_, _) => (1, 2, 3, 255), Png);
        var error = await Assert.ThrowsAsync<ConversionException>(() => _converter.ConvertAsync(path, 5, Preset.Defaults[4]));
        Assert.Contains("audio only", error.Message);
        Assert.Single(Directory.GetFiles(_folder));
    }
}
