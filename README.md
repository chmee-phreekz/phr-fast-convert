<img src="assets/phr-fast-convert.png" alt="Logo: two 16:9 rectangles of different sizes on an orange tile" width="96">

# phr-fast-convert

A Windows app that converts videos, audio files and images by drag and drop. You set up six presets once, then drop files on them.

![Window with six colored presets and the settings of preset 1](docs/settings.png)

- [Install](#install)
- [Hardware acceleration](#hardware-acceleration)
- [Quick start](#quick-start)
- [Preset settings](#preset-settings)
- [While converting](#while-converting)
- [Command line](#command-line)
- [Your own sizes and bitrates](#your-own-sizes-and-bitrates)
- [How files are converted](#how-files-are-converted)
- [Build](#build)
- [License](#license)

## Install

1. Download the ZIP from the [latest release](https://github.com/chmee-phreekz/phr-fast-convert/releases/latest) and unpack it.
2. Start `phr-fast-convert.exe`. FFmpeg is included, nothing else needs to be installed.

The app is not signed, so Windows may show a warning the first time. Before Windows 11 24H2, a black console window flashes briefly when you start the app. That is harmless.

## Hardware acceleration

When the app starts, it tests what the graphics card can do and shows the result in the title bar, for example `phr-fast-convert | NVENC · Vulkan · DX12`:

| Label | Meaning | Used for |
| --- | --- | --- |
| `NVENC`, `AMF`, `QSV` | Video encoder of an NVIDIA, AMD or Intel graphics card | Encoder “GPU” |
| `Vulkan` or `OpenCL` | Computing on the graphics card. Vulkan is preferred. | Denoising “Strong” |
| `DX12` | DirectX 12 for neural networks | Superscale |
| `CPU only` | None of these work | |

What runs where:

| Step | With a suitable graphics card | Otherwise |
| --- | --- | --- |
| Decoding | CPU (FFmpeg) | CPU (FFmpeg) |
| Denoising Fast | CPU, algorithm hqdn3d | the same |
| Denoising Strong | graphics card, algorithm nlmeans | CPU, the same algorithm |
| Superscale | graphics card, neural network Real-ESRGAN | CPU, the same network |
| Scaling, sharpening, HDR to SDR | CPU (FFmpeg) | CPU (FFmpeg) |
| Encoding | graphics card, if the preset is set to “GPU” | CPU, x264 or x265 |

Everything also works on the CPU. If a label is missing, the CPU takes over that step, which is slower. Superscaling a video on the CPU takes seconds per frame, so it only makes sense for images and very short clips.

If the computer has two graphics cards, as many laptops do, the app uses the more powerful one. If a label is missing although your card should support it, update the graphics driver first.

## Quick start

1. Click a preset, choose its settings and click **Save preset**. Click the preset again to close the settings without saving. If you had changed something, **Undo** brings it back for a few seconds.
2. Drop one or more files, or a folder, on the preset. For a folder, only the files directly inside it are converted.

The new file is saved next to the original, for example `Interview_P1_202612282130.mp4`: name, preset number, date and time. Existing files are never overwritten.

## Preset settings

| Setting | Choices |
| --- | --- |
| **Name** | Any text. Left empty, the preset gets a name such as “FHD small”. |
| **Resolution** | Original, UHD, FHD, 900p, HD, your [own sizes](#your-own-sizes-and-bitrates), or Audio only |
| **fps** | Original, 23.976, 24, 25, 29.97, 30, 50, 59.94 or 60 |
| **Bitrate** | Big, Normal or Small. The list shows the value in Mbit/s. |
| **Codec** | x264, x265 8-bit or x265 10-bit |
| **Encoder** | CPU or GPU (NVIDIA NVENC, AMD AMF or Intel Quick Sync) |
| **Color** | Color of the tile, from the picker or as a hex value |
| **Audio** | AAC normalized or Passthrough. For Audio only: MP3 192, AAC 192 or Opus 160 kbit/s |
| **Denoising** | Off, Fast or Strong |
| **Superscale** | Off or On, very slow without a graphics card with DirectX 12 |
| **Sharpening** | Off, Light or Medium |

The tile shows the most important settings, for example `1920x1080@24p` and `8 Mbit/s AAC`. `@orig` means that the frame rate of the original is kept. While a file is converting, its real frame rate is shown instead.

With **Audio only**, the audio list offers the three formats and the video settings are switched off:

![Settings of an audio-only preset](docs/audio-only.png)

**Which codec?** x264 creates H.264, which plays everywhere, and is the default. x265 creates H.265 (HEVC). It looks better at the same bitrate, but encoding on the CPU takes about twice as long, and some older devices and browsers cannot play it. x265 10-bit shows fewer steps in smooth areas such as skies, and it is the only choice that keeps [HDR](#hdr).

**CPU or GPU?** The CPU gives the best quality for the bitrate and is the default. The GPU is usually faster and keeps the CPU free, but can look slightly worse at low bitrates. The app finds the graphics card by itself. If none can encode the video with the chosen codec, it uses the CPU and tells you.

## While converting

![Progress of a running conversion](docs/progress.png)

The upper row shows the position in the queue, the file name, resolution, frame rate, codecs and brightness range of the original, and the estimated total and remaining time. The preset in use glows, and the progress bar has its color.

**Range** shows `SDR` or `HDR`. `HDR → SDR` means that the video is being converted because the codec of the preset cannot keep HDR.

The three small bars show where the time per frame goes. The highest bar is what slows the conversion down most. The values are estimates.

- **D** Decode: reading the original
- **C** Calculate: denoising, superscaling, scaling, sharpening
- **E** Encode: writing the new file

You can drop more files at any time, they are added to the queue. The list below the progress shows all of them, and **Remove** takes out a waiting one. If you open a preset meanwhile, a line below its settings keeps showing the progress. So does the icon in the taskbar.

**Cancel** stops the whole queue and removes the unfinished file. It asks first if more than a few seconds of work would be lost.

When everything is done, the list stays until you close it. **Show in folder** opens the folder with the new file selected, **Try again** repeats a failed file with the current settings of its preset.

## Command line

The same `phr-fast-convert.exe` works as a command line tool when you start it with arguments. It uses the presets you saved in the app.

```
phr-fast-convert --preset <number or name> <file> [<file> ...]
phr-fast-convert --list
```

| Option | Meaning |
| --- | --- |
| `-p`, `--preset` | Preset 1 to 6 or its name |
| `-l`, `--list` | Lists all presets with their settings |
| `-h`, `--help` | Shows the help |
| `--version` | Shows the version |
| `--` | Everything after this is a file, even if it starts with `-` |

Examples:

```
phr-fast-convert --preset 1 "C:\Videos\Interview.mov"
phr-fast-convert --preset "FHD small" C:\Videos\*.mov
```

For scripts:

- The paths of the new files go to the standard output, one per line. Progress and errors go to the error output.
- Exit code: 0 = all done, 1 = at least one file failed, 2 = wrong usage, 130 = cancelled.
- If one file fails, the others are still converted.

```powershell
$new = & "C:\Tools\phr-fast-convert\phr-fast-convert.exe" --preset 1 "C:\Videos\Interview.mov"
if ($LASTEXITCODE -eq 0) { Copy-Item $new "D:\Upload" }
```

## Your own sizes and bitrates

Sizes and bitrates are stored in this file. The app creates it the first time it starts:

```
%AppData%\phr-fast-convert\config.json
```

Paste the path into the address bar of the Explorer to open it. You can change values, add sizes and remove sizes with any text editor:

```json
{
  "sizes": [
    { "name": "UHD", "width": 3840, "height": 2160, "big": 40, "normal": 30, "small": 20 },
    { "name": "QHD", "width": 2560, "height": 1440, "big": 30, "normal": 18, "small": 10.5 },
    { "name": "FHD", "width": 1920, "height": 1080, "big": 25, "normal": 14, "small": 8 },
    { "name": "Square", "width": 1080, "height": 1080, "big": 16, "normal": 10, "small": 6 }
  ]
}
```

| Field | Meaning |
| --- | --- |
| `name` | Shown in the list and in the preset name. Every name may be used once. `Original` and `AudioOnly` are reserved. |
| `width`, `height` | Frame the video has to fit into. Even numbers from 16 to 16384. |
| `big`, `normal`, `small` | Bitrates in Mbit/s from 0.1 to 1000. Use a point for decimals. |

- Every size needs all six fields. The order in the file is the order in the list. Comments with `//` are allowed.
- Changes take effect the next time the app starts, and right away on the command line.
- If the file contains an error, a note at the top of the window names it, and the built-in values are used. Your file is not changed.
- Delete the file to get it back with the built-in values.
- If a preset uses a size you removed, its tile shows “Size missing in config.json”. Choose another size in the preset to use it for videos and images again.

The presets are stored in `presets.json` in the same folder. Copy both files to use your setup on another computer.

## How files are converted

**Built-in sizes and bitrates**

| Resolution | Size | Big | Normal | Small |
| --- | --- | --- | --- | --- |
| UHD | 3840 × 2160 | 40 Mbit/s | 30 Mbit/s | 20 Mbit/s |
| FHD | 1920 × 1080 | 25 Mbit/s | 14 Mbit/s | 8 Mbit/s |
| 900p | 1600 × 900 | 20 Mbit/s | 12 Mbit/s | 7 Mbit/s |
| HD | 1280 × 720 | 10 Mbit/s | 7 Mbit/s | 5 Mbit/s |
| Original | unchanged | value of the closest size | value of the closest size | value of the closest size |

**Bitrate and CRF compared**

The app encodes with a target bitrate (VBR) that may briefly rise to 1.5 times its value. If you know CRF from other programs, this table shows which CRF value creates about the same bitrate with x264, preset medium, at 25 fps:

| Size | Bitrate | Camera footage | Camera footage with noise | Animation |
| --- | --- | --- | --- | --- |
| FHD | 25 Mbit/s | 16–18 | 20–21 | 11 |
| FHD | 14 Mbit/s | 20–21 | 22 | 15 |
| FHD | 12 Mbit/s | 21 | 22–23 | 16 |
| FHD | 8 Mbit/s | 23–25 | 24–25 | 20 |
| HD | 10 Mbit/s | 17–18 | 21–26 | 13 |
| HD | 7 Mbit/s | 19–21 | 23–28 | 15 |
| HD | 5 Mbit/s | 21–24 | 24–29 | 17 |

These are rough guide values, measured with a few short clips. They depend heavily on the content: at CRF 20, our FHD clips needed between 8 and 31 Mbit/s. CRF keeps the quality constant and lets the file size vary, a bitrate does the opposite.

**Video**

- Videos always become MP4 with H.264 or H.265 and square pixels. The aspect ratio stays: if the video is wider than the chosen size, the width is fixed, otherwise the height. Smaller videos are enlarged.
- The steps always run in this order: denoising, superscaling, scaling, sharpening, encoding.
- HDR is kept or converted to SDR, see [HDR](#hdr).

**Resolution “Original”**

- The bitrate comes from the size closest to the video. A 1920 × 1080 video gets the values of FHD, a 640 × 360 video those of HD. Portrait videos count like landscape videos.
- Superscaling has no effect, because nothing is enlarged.
- Videos with an odd width or height lose one pixel, because the codecs need even values.

<a id="hdr"></a>**HDR**

| Codec of the preset | HDR10 and HLG videos |
| --- | --- |
| x264, x265 8-bit | Converted to SDR (BT.709). Highlights are compressed instead of cut off. |
| x265 10-bit | Stay HDR. Color space, transfer curve, mastering display, MaxCLL and MaxFALL are passed on. |

- Denoising, superscaling and sharpening keep the 10 bits and the HDR metadata.
- HDR10+ and Dolby Vision add data for every single scene. These are dropped, and the video is treated as the HDR10 or HLG video it is based on.
- Dolby Vision profile 5, used by some streaming services, has no such base. The app reports an error instead of creating wrong colors.
- SDR videos stay SDR, also with x265 10-bit.

**Frame rate**

- The result always has a constant frame rate, even if the original has a variable one.
- Interlaced video such as 1080i50 becomes 25 frames per second with “Original”. Choose 50 to keep the full motion.
- Some files, often FLV, report a wrong frame rate such as 1000. In that case the app measures the rate in the first minute and rounds it to the nearest common value. If that is not possible, it uses 25. Real high rates such as 120 are kept.

**Audio**

- AAC: every track becomes stereo at 160 kbit/s, normalized to a peak of −3 dBFS.
- Passthrough: tracks stay unchanged. Formats that do not fit into MP4, mainly PCM, become AAC.
- Audio only: MP3 (`.mp3`), AAC (`.m4a`) or Opus (`.opus`), stereo, normalized to −3 dBFS. If there are several tracks, the first one is used.
- Audio files dropped on a video preset become MP3.

**Images**

- PNG, JPEG, TIFF, WebP, BMP, GIF and others follow the same size rules and always become PNG. Transparency, 16 bit and the color profile are kept.
- Superscaling and sharpening follow the preset. Images are never denoised.
- HEIC and AVIF are not supported yet. An animated GIF is treated like a video.

**Denoising, superscaling, sharpening**

- All three are off by default and can be combined freely.
- Denoising **Strong** is for heavy noise and also smooths fine detail. It uses the FFmpeg filter nlmeans, on the graphics card through Vulkan or OpenCL, otherwise much slower on the CPU.
- Denoising **Fast** uses the FFmpeg filter hqdn3d on the CPU. It takes little time and suits light noise. Against heavy noise it does very little, use Strong there. Presets saved with the former level Light now use Fast.
- Superscaling enlarges smaller videos and images with the neural network Real-ESRGAN. It uses a graphics card with DirectX 12, otherwise the much slower CPU.
- Sharpening uses the FFmpeg filter cas, which sharpens edges without bright or dark fringes.

To try them out, use the [test video](testvideo) with three noise levels.

## Build

You need the .NET 10 SDK, and FFmpeg 8 in the PATH for the tests.

```
dotnet test tests/PhrFastConvert.Tests
dotnet publish src/PhrFastConvert -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish/app
```

`ffmpeg.exe` and `ffprobe.exe` with their DLLs belong in the folder `ffmpeg` next to the app or in the PATH. The workflow in `.github/workflows` builds the finished package.

## License

The code is licensed under the [MIT license](LICENSE). The finished package contains the licenses of all components in the folder `licenses`:

- **FFmpeg** is a separate program under the GPL, built by [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds). The exact version and the source code are listed in `ffmpeg/SOURCE.txt`.
- **Real-ESRGAN** ([xinntao/Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN), realesr-general-wdn-x4v3, BSD-3-Clause) provides the models for superscaling. `tools/build_realesrgan_onnx.py` creates them again.
- **ONNX Runtime** and **.NET** are licensed under the MIT license, **DirectML** under the license terms of Microsoft.
- The **test video** is licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), not under the MIT license. It is an edited version of “El Fuente” (Netflix Open Content), see [SOURCE.md](testvideo/SOURCE.md). It is not part of the finished package.
