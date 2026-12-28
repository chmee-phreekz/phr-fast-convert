# Startet die echte App, stellt ein Preset ein, konvertiert eine Datei und prüft das Ergebnis.
param([Parameter(Mandatory)][string]$App)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$auto = [System.Windows.Automation.AutomationElement]
New-Item -ItemType Directory -Force screenshots | Out-Null

function Find($name, $root = $script:window, $seconds = 15) {
    $condition = [System.Windows.Automation.PropertyCondition]::new($auto::NameProperty, $name)
    for ($i = 0; $i -lt $seconds * 5; $i++) {
        $found = $root.FindFirst('Descendants', $condition)
        if ($found) { return $found }
        Start-Sleep -Milliseconds 200
    }
    throw "Nicht gefunden: $name"
}
function Click($name) { (Find $name).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 500 }
function Set-Color($hex) {
    (Find 'Hex-Farbe').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($hex)
    Start-Sleep -Milliseconds 300
}
function Photo($name) {
    $screen = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $image = [System.Drawing.Bitmap]::new($screen.Width, $screen.Height)
    [System.Drawing.Graphics]::FromImage($image).CopyFromScreen($screen.Location, [System.Drawing.Point]::Empty, $screen.Size)
    $image.Save("$PWD/screenshots/$name.png")
}

Set-DisplayResolution -Width 1920 -Height 1080 -Force

# Beide Programme müssen das Logo als Symbol tragen. Oben in der Mitte ist die Kachel orange.
foreach ($exe in $App, (Join-Path (Split-Path $App) 'phr-fast-convert-cli.exe')) {
    $color = [System.Drawing.Icon]::ExtractAssociatedIcon((Resolve-Path $exe)).ToBitmap().GetPixel(16, 3)
    if ($color.R -ne 255 -or $color.G -ne 136 -or $color.B -ne 0) { throw "Falsches Symbol: $exe $color" }
}

$folder = New-Item -ItemType Directory -Force "$env:TEMP/phr-ui"
$source = Join-Path $folder.FullName 'Probe.mov'
ffmpeg -v error -y -f lavfi -i testsrc2=s=640x360:d=10:r=25 -f lavfi -i sine=440:d=10 -c:v mpeg4 -c:a pcm_s16le $source

$process = Start-Process $App -PassThru
try {
    for ($i = 0; $i -lt 150 -and $process.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 200; $process.Refresh() }
    if ($process.MainWindowHandle -eq 0) { throw 'Kein Fenster' }
    $window = $auto::FromHandle($process.MainWindowHandle)
    Start-Sleep 1
    Photo '1-start'
    $closed = $window.Current.BoundingRectangle.Height

    [System.Windows.Forms.Cursor]::Position = [System.Drawing.Point]::new(0, 0)
    Click 'FHD big'; Set-Color '#2F9E8F'
    Click 'UHD normal'; Set-Color '#5B6EE1'
    Click 'HD small'; Set-Color '#C2478D'
    Click 'Audio MP3'; Set-Color '#E3C23C'
    Photo 'nur-audio'
    Click 'FHD small'; Set-Color '#FF8800'; Click 'Bildrate 25'
    Photo 'readme'
    Click 'Bildrate 50'
    Click 'Ziel Wie Original'
    Find 'Original small' | Out-Null
    Photo 'original'
    Click 'Ziel UHD'
    Click 'Bitrate Big'
    Find 'UHD big' | Out-Null
    Set-Color 'f80'
    Click 'Denoising Leicht'
    Click 'Superscaling An'
    Click 'Superscaling Aus'
    Photo '2-einstellen'
    if ($window.Current.BoundingRectangle.Height -le $closed) { throw 'Einstellungen nicht sichtbar' }

    # Der Dateidialog blockiert den Klick, deshalb kommt die Eingabe aus einem eigenen Prozess.
    $typing = Start-Job -ArgumentList $source { param($path)
        Add-Type -AssemblyName System.Windows.Forms
        Start-Sleep 5
        [System.Windows.Forms.SendKeys]::SendWait($path + '{ENTER}')
    }
    Click 'Dateien wählen …'
    Find 'Abbrechen' | Out-Null
    Start-Sleep 4
    Photo '3-fortschritt'
    for ($i = 0; $i -lt 480 -and !($output = Get-ChildItem $folder -Filter 'Probe_P1_*.mp4'); $i++) { Start-Sleep -Milliseconds 250 }
    if (!$output) { throw 'Keine Ausgabedatei' }
    Photo '4-fertig'
    $stream = ffprobe -v error -show_entries stream=codec_name,width,height,r_frame_rate -of csv=p=0 $output[0].FullName
    Write-Host "Ergebnis: $($output[0].Name) $stream"
    if ("$stream" -ne 'h264,3840,2160,50/1 aac,0/0') { throw "Unerwartet: $stream" }

    Start-Sleep 5
    if ([Math]::Abs($window.Current.BoundingRectangle.Height - $closed) -gt 1) { throw 'Unterer Bereich ist noch sichtbar' }
    $saved = Get-Content "$env:APPDATA/phr-fast-convert/presets.json" -Raw | ConvertFrom-Json
    if ($saved[0].Target -ne 'Uhd' -or $saved[0].Quality -ne 'Big' -or $saved[0].FrameRate -ne 'Fps50' -or $saved[0].Color -ne '#FF8800' -or $saved[0].Denoise -ne 'Light' -or $saved[0].Superscale) { throw 'Preset nicht gespeichert' }

    # Dasselbe Preset über die Kommandozeile, mit den eben in der App gespeicherten Einstellungen.
    $cli = Join-Path (Split-Path $App) 'phr-fast-convert-cli.exe'
    & $cli --list
    $result = & $cli --preset 1 $source
    if ($LASTEXITCODE -ne 0) { throw "Kommandozeile endete mit $LASTEXITCODE" }
    $stream = ffprobe -v error -show_entries stream=codec_name,width,height,r_frame_rate -of csv=p=0 $result
    Write-Host "Ergebnis: Kommandozeile $(Split-Path $result -Leaf) $stream"
    if ("$stream" -ne 'h264,3840,2160,50/1 aac,0/0') { throw "Unerwartet: $stream" }
}
catch { Photo 'fehler'; throw }
finally { if (!$process.HasExited) { $process.Kill() } }
