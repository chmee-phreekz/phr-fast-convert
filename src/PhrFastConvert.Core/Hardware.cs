namespace PhrFastConvert.Core;

/// <summary>Was die Grafikkarte dieses Rechners der App abnehmen kann. Alles wird ausprobiert statt aus Namen und Treibern geraten.</summary>
/// <param name="Encoders">Kürzel der Encoder, die funktionieren.</param>
/// <param name="Denoiser">„Vulkan“ oder „OpenCL“, je nachdem, womit das Denoising auf der Grafikkarte läuft. Leer, wenn die CPU rechnet.</param>
/// <param name="DirectX12">Superscaling auf der Grafikkarte.</param>
public sealed record Hardware(IReadOnlyList<string> Encoders, string Denoiser, bool DirectX12)
{
    /// <summary>Kürzel für den Fensterkopf, zum Beispiel „NVENC · Vulkan · DX12“.</summary>
    public string Label
    {
        get
        {
            string[] parts = [.. Encoders, .. Denoiser.Length > 0 ? [Denoiser] : (string[])[], .. DirectX12 ? ["DX12"] : (string[])[]];
            return parts.Length > 0 ? string.Join(" · ", parts) : "CPU only";
        }
    }

    /// <summary>Umkehrung von <see cref="Label"/>. Der Bedienungstest spielt damit eine Grafikkarte vor, die der Testrechner nicht hat.</summary>
    public static Hardware Parse(string label)
    {
        var parts = label.Split(['·', ',', ' '], StringSplitOptions.RemoveEmptyEntries);
        return new(GpuEncoder.All.Select(e => e.Label).Where(parts.Contains).ToArray(), parts.FirstOrDefault(p => p is "Vulkan" or "OpenCL") ?? "", parts.Contains("DX12"));
    }

    public static async Task<Hardware> DetectAsync(string ffmpeg, CancellationToken cancel = default)
    {
        var encoders = Task.WhenAll(GpuEncoder.All.Select(async e =>
            (e.Label, Works: await GpuEncoder.WorksAsync(ffmpeg, e, VideoCodec.X264, 1280, 720, cancel))));
        var denoiser = DenoiseFilter.FindGpuAsync(ffmpeg, cancel);
        var directX = Task.Run(Superscaler.IsSupported, cancel);
        await Task.WhenAll(encoders, denoiser, directX);
        return new(encoders.Result.Where(e => e.Works).Select(e => e.Label).ToArray(), denoiser.Result?.Api ?? "", directX.Result);
    }
}
