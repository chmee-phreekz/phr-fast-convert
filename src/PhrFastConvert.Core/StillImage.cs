using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace PhrFastConvert.Core;

/// <summary>Rohes Bild mit vier Kanälen (RGBA), acht oder sechzehn Bit (Little Endian) je Kanal.</summary>
public sealed record RawImage(int Width, int Height, bool Deep, byte[] Data)
{
    public float Read(int index) => Deep ? BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(index * 2)) / 65535f : Data[index] / 255f;

    public bool HasTransparency
    {
        get
        {
            for (var i = 3; i < Width * Height * 4; i += 4)
                if (Read(i) < 1) return true;
            return false;
        }
    }
}

/// <summary>Rechnet Einzelbilder um. Transparenz bleibt erhalten und bekommt keine farbigen Säume.</summary>
public static partial class StillImage
{
    public static bool IsDeep(string pixelFormat) => DeepFormat().IsMatch(pixelFormat);

    /// <summary>
    /// Skaliert mit Lanczos. Jeder Bildpunkt zählt dabei nur so viel, wie er deckt: Die unsichtbare Farbe
    /// durchsichtiger Stellen läuft so nicht in die Kanten.
    /// </summary>
    public static RawImage Resize(RawImage source, int width, int height, CancellationToken cancel = default)
    {
        var (columns, rows) = (Weights(source.Width, width), Weights(source.Height, height));
        var bytes = new byte[checked(width * height * (source.Deep ? 8 : 4))];
        var ready = new Dictionary<int, float[]>();
        var line = new float[source.Width * 4];
        var sum = new float[width * 4];

        for (var y = 0; y < height; y++)
        {
            cancel.ThrowIfCancellationRequested();
            var (firstRow, rowWeights) = rows[y];
            foreach (var old in ready.Keys.Where(k => k < firstRow).ToArray()) ready.Remove(old);
            Array.Clear(sum);
            for (var r = 0; r < rowWeights.Length; r++)
            {
                if (!ready.TryGetValue(firstRow + r, out var row)) ready[firstRow + r] = row = ResizeRow(source, firstRow + r, columns, line);
                var weight = rowWeights[r];
                for (var i = 0; i < sum.Length; i++) sum[i] += row[i] * weight;
            }
            for (var x = 0; x < width; x++)
            {
                var alpha = Math.Clamp(sum[x * 4 + 3], 0, 1);
                for (var c = 0; c < 4; c++)
                {
                    var value = c == 3 ? alpha : alpha > 0 ? Math.Clamp(sum[x * 4 + c] / alpha, 0, 1) : 0;
                    var i = (y * width + x) * 4 + c;
                    if (source.Deep) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), (ushort)MathF.Round(value * 65535));
                    else bytes[i] = (byte)MathF.Round(value * 255);
                }
            }
        }
        return new(width, height, source.Deep, bytes);
    }

    private static float[] ResizeRow(RawImage source, int y, (int First, float[] Values)[] columns, float[] line)
    {
        for (var x = 0; x < source.Width; x++)
        {
            var i = (y * source.Width + x) * 4;
            var alpha = source.Read(i + 3);
            for (var c = 0; c < 3; c++) line[x * 4 + c] = source.Read(i + c) * alpha;
            line[x * 4 + 3] = alpha;
        }
        var result = new float[columns.Length * 4];
        for (var x = 0; x < columns.Length; x++)
        {
            var (first, values) = columns[x];
            float r = 0, g = 0, b = 0, a = 0;
            for (var k = 0; k < values.Length; k++)
            {
                var (i, weight) = ((first + k) * 4, values[k]);
                r += line[i] * weight; g += line[i + 1] * weight; b += line[i + 2] * weight; a += line[i + 3] * weight;
            }
            (result[x * 4], result[x * 4 + 1], result[x * 4 + 2], result[x * 4 + 3]) = (r, g, b, a);
        }
        return result;
    }

    private static (int First, float[] Values)[] Weights(int from, int to)
    {
        // Beim Verkleinern wird der Filter breiter, damit nichts flimmert.
        double step = (double)from / to, stretch = Math.Max(1, step), reach = 3 * stretch;
        return Enumerable.Range(0, to).Select(i =>
        {
            var center = (i + 0.5) * step - 0.5;
            int first = Math.Max(0, (int)Math.Ceiling(center - reach)), last = Math.Min(from - 1, (int)Math.Floor(center + reach));
            var values = Enumerable.Range(first, last - first + 1).Select(p => Lanczos((p - center) / stretch)).ToArray();
            var total = values.Sum();
            return (first, values.Select(v => (float)(v / total)).ToArray());
        }).ToArray();
    }

    private static double Lanczos(double x)
    {
        if (Math.Abs(x) < 1e-9) return 1;
        if (Math.Abs(x) >= 3) return 0;
        var p = Math.PI * x;
        return 3 * Math.Sin(p) * Math.Sin(p / 3) / (p * p);
    }

    /// <summary>
    /// Durchsichtige Punkte direkt neben sichtbaren übernehmen deren Farbe. Sonst hält das Schärfen ihr unsichtbares Schwarz für eine Kante.
    /// </summary>
    public static RawImage ColorHiddenEdges(RawImage image)
    {
        var size = image.Deep ? 8 : 4;
        var data = (byte[])image.Data.Clone();
        for (var y = 0; y < image.Height; y++)
            for (var x = 0; x < image.Width; x++)
            {
                var to = y * image.Width + x;
                if (image.Read(to * 4 + 3) > 0) continue;
                // Der deckendste Nachbar hat die verlässlichste Farbe.
                var (best, from) = (0f, -1);
                for (var ny = Math.Max(0, y - 1); ny <= Math.Min(image.Height - 1, y + 1); ny++)
                    for (var nx = Math.Max(0, x - 1); nx <= Math.Min(image.Width - 1, x + 1); nx++)
                        if (image.Read((ny * image.Width + nx) * 4 + 3) is var alpha && alpha > best) (best, from) = (alpha, ny * image.Width + nx);
                if (from >= 0) image.Data.AsSpan(from * size, size * 3 / 4).CopyTo(data.AsSpan(to * size));
            }
        return image with { Data = data };
    }

    /// <summary>Trennt ein Bild für das Superscaling in Farbe und Deckkraft, beide als RGB mit acht Bit.</summary>
    public static (byte[] Color, byte[] Alpha) Split(RawImage image)
    {
        var count = image.Width * image.Height;
        var (color, alpha) = (new byte[count * 3], new byte[count * 3]);
        var known = new bool[count];
        var edge = new Queue<int>();
        for (var i = 0; i < count; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                color[i * 3 + c] = To8Bit(image.Read(i * 4 + c));
                alpha[i * 3 + c] = To8Bit(image.Read(i * 4 + 3));
            }
            known[i] = image.Read(i * 4 + 3) > 0;
            if (known[i]) edge.Enqueue(i);
        }
        // Durchsichtige Stellen übernehmen die Farbe ihrer sichtbaren Nachbarn. Sonst mischt das Netz ihre unsichtbare Farbe in die Kante.
        while (edge.TryDequeue(out var i))
        {
            var x = i % image.Width;
            Spread(i, i - 1, x > 0);
            Spread(i, i + 1, x < image.Width - 1);
            Spread(i, i - image.Width, i >= image.Width);
            Spread(i, i + image.Width, i < count - image.Width);
        }
        return (color, alpha);

        void Spread(int from, int to, bool inside)
        {
            if (!inside || known[to]) return;
            known[to] = true;
            color.AsSpan(from * 3, 3).CopyTo(color.AsSpan(to * 3));
            edge.Enqueue(to);
        }
    }

    public static RawImage Join(byte[] color, byte[]? alpha, int width, int height)
    {
        var data = new byte[checked(width * height * 4)];
        for (var i = 0; i < width * height; i++)
        {
            color.AsSpan(i * 3, 3).CopyTo(data.AsSpan(i * 4));
            data[i * 4 + 3] = alpha?[i * 3] ?? 255;
        }
        return new(width, height, false, data);
    }

    private static byte To8Bit(float value) => (byte)MathF.Round(value * 255);

    /// <summary>Holt das RGB-Farbprofil als fertigen iCCP-Block aus einer PNG-Datei.</summary>
    public static byte[] ColorProfileChunk(ReadOnlySpan<byte> png)
    {
        for (var at = 8; at + 12 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png[at..]);
            if (length < 0 || at + 12L + length > png.Length) break;
            if (png.Slice(at + 4, 4).SequenceEqual("iCCP"u8))
            {
                var body = png.Slice(at + 8, length);
                using var packed = new MemoryStream(body[(body.IndexOf((byte)0) + 2)..].ToArray());
                using var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Decompress);
                var header = new byte[20];
                // Profile für CMYK oder Graustufen passen nicht mehr, denn das Bild ist jetzt RGB.
                return zlib.ReadAtLeast(header, 20, throwOnEndOfStream: false) == 20 && header.AsSpan(16, 4).SequenceEqual("RGB "u8)
                    ? png.Slice(at, length + 12).ToArray() : [];
            }
            at += length + 12;
        }
        return [];
    }

    /// <summary>Position hinter Signatur und IHDR. Dort gehört das Farbprofil hin.</summary>
    public const int AfterHeader = 33;

    [GeneratedRegex(@"(48|64|(p|gray|ya)(9|10|12|14|16)|f(16|32))(le|be)?$")]
    private static partial Regex DeepFormat();
}
