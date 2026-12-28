Windows-App, die Videos, Audiodateien und Bilder per Drag & Drop mit fünf frei einstellbaren Presets konvertiert.

![Oberfläche](https://raw.githubusercontent.com/chmee-phreekz/phr-fast-convert/main/docs/oberflaeche.png)

**Installieren:** ZIP herunterladen, entpacken und `phr-fast-convert.exe` starten. FFmpeg ist dabei. Die App ist nicht signiert, deshalb kann Windows beim ersten Start warnen.

**Kann:**
- MP4 mit H.264 in UHD, FHD, 1600 × 900, HD oder der Originalgröße, je drei Bitraten, konstante Bildrate
- Ton unverändert oder als AAC Stereo, normalisiert auf −3 dBFS; reine Audiodateien als MP3
- Bilder als PNG nach denselben Größenregeln, mit Transparenz
- Denoising und Superscaling, pro Preset zuschaltbar. Superscaling braucht eine Grafikkarte mit DirectX 12.
- Konvertieren per Kommandozeile: `phr-fast-convert-cli --preset 1 "C:\Videos\Interview.mov"`

Die Lizenzen aller Bestandteile liegen im ZIP im Ordner `lizenzen`.
