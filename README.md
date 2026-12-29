<img src="assets/phr-fast-convert.png" alt="Logo: zwei verschieden große 16:9-Rechtecke auf einer orangen Kachel" width="96">

# phr-fast-convert

Windows-App, die Videos, Audiodateien und Bilder per Drag & Drop mit sechs frei einstellbaren Presets konvertiert.

![Oberfläche mit sechs farbigen Presets und den Einstellungen für Preset 1](docs/oberflaeche.png)

## Benutzen

1. Ein Quadrat anklicken, Name, Auflösung, fps, Bitrate, Farbe, Audio, Denoising, Superscale und Schärfen einstellen und „Preset speichern“ klicken. Ohne Speichern verfallen die Änderungen. Unter dem Namen steht zum Beispiel `1920x1080@24p` und `8 Mbit/s AAC`. Bei fps „Wie Original“ steht dort `@orig`, während des Konvertierens die echte Bildrate der Datei.
2. Dateien oder einen Ordner auf das Quadrat ziehen. Bei einem Ordner zählen nur die Dateien direkt darin.

Die neue Datei liegt im Ordner des Originals und heißt zum Beispiel `Interview_P1_202612282130.mp4`. Vorhandene Dateien werden nie überschrieben.
Während des Konvertierens zeigt die App für jede Datei die geschätzte Restzeit und Gesamtzeit. Die drei kleinen Balken daneben zeigen, wofür die Rechenzeit pro Bild gerade draufgeht: **D** Decode (Original lesen), **C** Calculate (Denoise, Superscaling, Skalieren, Schärfen), **E** Encode (Zieldatei schreiben). Der höchste Balken ist die Stufe, die am meisten bremst. Die Werte sind eine Schätzung.

## Kommandozeile

Dieselbe `phr-fast-convert.exe` arbeitet mit Argumenten als Kommandozeile, ohne Argumente öffnet sie das Fenster. Sie nutzt die Presets, die in der App eingestellt sind. Bis v0.52 gab es dafür eine eigene `phr-fast-convert-cli.exe`.

```
phr-fast-convert --preset 1 "C:\Videos\Interview.mov"
phr-fast-convert --preset "FHD small" C:\Videos\*.mov
phr-fast-convert --list
```

Die Pfade der neuen Dateien stehen in der Standardausgabe, Fortschritt und Fehler in der Fehlerausgabe. Rückgabewert: 0 = alles fertig, 1 = mindestens eine Datei fehlgeschlagen, 2 = falscher Aufruf, 130 = abgebrochen.

Vor Windows 11 24H2 blitzt beim Doppelklick auf die App kurz ein schwarzes Konsolenfenster auf. Das ist harmlos.

## Größen und Bitraten ändern

Die Größen und Bitraten der Auswahllisten stehen in `%AppData%\phr-fast-convert\config.json`. Die App legt die Datei beim ersten Start an, sie lässt sich mit jedem Texteditor ändern:

```
{
  "sizes": [
    { "name": "FHD", "width": 1920, "height": 1080, "big": 25, "normal": 14, "small": 8 },
    { "name": "QHD", "width": 2560, "height": 1440, "big": 30, "normal": 18, "small": 10.5 }
  ]
}
```

- `big`, `normal` und `small` sind Mbit/s. Kommazahlen brauchen einen Punkt. `width` und `height` müssen gerade sein.
- Änderungen gelten nach dem nächsten Start, auch für die Kommandozeile.
- Ist die Datei fehlerhaft, gelten die eingebauten Werte aus der Tabelle unten, und oben im Fenster steht ein Hinweis. Die Datei bleibt dabei unverändert. Wird sie gelöscht, entsteht sie neu.
- Fehlt eine Größe, die ein Preset noch benutzt, zeigt sein Quadrat „Größe fehlt in config.json“. Es konvertiert dann keine Videos und Bilder, bis eine andere Größe gewählt ist.

## Regeln

| Ziel | Größe | Big | Normal | Small |
| --- | --- | --- | --- | --- |
| UHD | 3840 × 2160 | 40 Mbit/s | 30 Mbit/s | 20 Mbit/s |
| FHD | 1920 × 1080 | 25 Mbit/s | 14 Mbit/s | 8 Mbit/s |
| 900p | 1600 × 900 | 20 Mbit/s | 12 Mbit/s | 7 Mbit/s |
| HD | 1280 × 720 | 10 Mbit/s | 7 Mbit/s | 5 Mbit/s |
| Wie Original | unverändert | Wert der nächstliegenden Größe | ebenso | ebenso |

- Video wird immer MP4 mit H.264. Breiter als 16:9: Die Breite ist fest. Schmaler: Die Höhe ist fest. Pixel sind immer 1:1, kleinere Videos werden hochskaliert.
- „Wie Original“ lässt die Auflösung von Videos und Bildern unverändert.
  - Big, Normal und Small nehmen die Bitrate der Größe, die dem Original am nächsten liegt. Ein Video mit 1920 × 1080 bekommt also die Werte von FHD, eines mit 640 × 360 die von HD. Hochformat zählt wie Querformat.
  - Superscaling hat hier keine Wirkung, weil nichts vergrößert wird.
  - Nicht quadratische Pixel werden trotzdem 1:1 umgerechnet. Videos mit ungerader Breite oder Höhe verlieren einen Pixel, weil H.264 gerade Werte braucht.
- Bildrate: „Wie Original“ oder fest 23,976, 24, 25, 29,97, 30, 50, 59,94 oder 60. Das Ergebnis hat immer eine konstante Bildrate, auch wenn das Original eine variable hat. Bei Halbbildern (etwa 1080i50) ergibt „Wie Original“ 25 Bilder pro Sekunde, mit der Einstellung 50 bleibt die volle Bewegung erhalten. Nennt eine Datei eine unglaubwürdige Bildrate (manche FLV behaupten 1000), misst die App sie an den Bildern der ersten Minute nach und rundet auf den nächsten üblichen Wert. Geht das nicht, gelten 25 Bilder pro Sekunde. Echte hohe Bildraten wie 120 bleiben erhalten.
- Tonspuren: Passthrough lässt sie unverändert. AAC Stereo (160 kbit/s) normalisiert jede Spur auf einen Spitzenpegel von −3 dBFS. Tonformate, die nicht in MP4 passen, vor allem PCM, werden auch bei Passthrough zu AAC.
- Bilder (PNG, JPEG, TIFF, WebP, BMP, GIF und weitere) folgen denselben Größenregeln und werden immer PNG. Transparenz, 16 Bit und das Farbprofil bleiben erhalten. Superscaling folgt dem Preset, Denoising gibt es bei Bildern nie. HEIC und AVIF gehen noch nicht. Ein animiertes GIF wird wie ein Video behandelt.
- Reine Audiodateien und das Ziel „Nur Audio“ ergeben Stereo, normalisiert auf −3 dBFS. Bei mehreren Tonspuren zählt die erste. „Nur Audio“ schreibt wahlweise MP3 mit 192 kbit/s (`.mp3`), AAC mit 192 kbit/s (`.m4a`) oder Opus mit 160 kbit/s (`.opus`). Audiodateien auf einem Video-Preset werden MP3.
- Denoising (aus, leicht, stark) läuft immer als erster Schritt am unveränderten Original. Es nutzt den FFmpeg-Filter nlmeans, auf der Grafikkarte über Vulkan, sonst deutlich langsamer auf der CPU.
- Superscaling vergrößert kleinere Videos mit Real-ESRGAN statt mit Lanczos. Es braucht eine Grafikkarte mit DirectX 12. Bei HDR und BT.2020 oder wenn das Bild nicht wächst, bleibt es bei Lanczos.
- Schärfen (aus, leicht, mittel) ist immer der letzte Schritt, nach Denoising, Superscaling und Skalieren. Es wirkt auch ohne die beiden anderen und gilt für Videos und Bilder. Es nutzt den FFmpeg-Filter cas, der Kanten ohne helle oder dunkle Säume schärft. Die Transparenz von Bildern bleibt unverändert.
- Denoising, Superscaling und Schärfen sind in jedem Preset einzeln zuschaltbar und standardmäßig aus.
- HDR-Videos behalten ihre Farbkennung, werden aber nicht in SDR umgerechnet.

## Bauen

Nötig ist das .NET-10-SDK.

```
dotnet test tests/PhrFastConvert.Tests
dotnet publish src/PhrFastConvert -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish/app
```

`ffmpeg.exe` und `ffprobe.exe` (samt DLLs) gehören in den Ordner `ffmpeg` neben der App oder in den PATH. Der Workflow unter `.github/workflows` baut das fertige Paket.

## Lizenz

Der Code steht unter der MIT-Lizenz. Im fertigen Paket liegen die Lizenzen aller Bestandteile im Ordner `lizenzen`:

- **FFmpeg** ist ein eigenes Programm unter der GPL. Es stammt von [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds). Genaue Version und Quellcode stehen in `ffmpeg/QUELLCODE.txt`.
- **Real-ESRGAN** ([xinntao/Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN), realesr-general-wdn-x4v3, BSD-3-Clause) liefert die Modelle für das Superscaling. `tools/build_realesrgan_onnx.py` erzeugt sie neu.
- **ONNX Runtime** und **.NET** stehen unter der MIT-Lizenz, **DirectML** unter den Lizenzbedingungen von Microsoft.
- Das **Testvideo** im Ordner [testvideo](testvideo) steht unter [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), nicht unter der MIT-Lizenz. Es ist eine bearbeitete Fassung von „El Fuente“ (Netflix Open Content) mit drei Rauschstufen zum Ausprobieren von Denoising und Superscaling. Einzelheiten stehen in [QUELLE.md](testvideo/QUELLE.md). Im fertigen Paket ist es nicht enthalten.
