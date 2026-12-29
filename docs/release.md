Windows app that converts videos, audio files and images by drag and drop, with six presets you set up yourself.

![Window with six colored presets](https://raw.githubusercontent.com/chmee-phreekz/phr-fast-convert/main/docs/settings.png)

**Install:** download the ZIP, unpack it and start `phr-fast-convert.exe`. FFmpeg is included. The app is not signed, so Windows may show a warning the first time.

**What it does:**
- MP4 with H.264 or H.265 (8 or 10 bit) in UHD, FHD, 1600 × 900, HD, the original size or your own sizes, always with a constant frame rate
- Encoding on the CPU or on NVIDIA, AMD and Intel graphics
- HDR is kept with 10 bit, otherwise converted to SDR
- Audio unchanged or as normalized AAC; audio only as MP3, AAC or Opus
- Images as PNG with the same size rules, including transparency
- Optional denoising, superscaling and sharpening for each preset. Superscaling needs a graphics card with DirectX 12.
- Command line: `phr-fast-convert --preset 1 "C:\Videos\Interview.mov"`

Everything is described in the [README](https://github.com/chmee-phreekz/phr-fast-convert#readme). The licenses of all components are in the folder `licenses` inside the ZIP.
