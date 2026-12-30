# Startet die echte App, stellt ein Preset ein, konvertiert eine Datei und prüft das Ergebnis.
param([Parameter(Mandatory)][string]$App)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$auto = [System.Windows.Automation.AutomationElement]
New-Item -ItemType Directory -Force screenshots | Out-Null

function Find($name, $root = $script:window, $seconds = 15, $type) {
    $condition = [System.Windows.Automation.PropertyCondition]::new($auto::NameProperty, $name)
    if ($type) {
        $condition = [System.Windows.Automation.AndCondition]::new($condition,
            [System.Windows.Automation.PropertyCondition]::new($auto::ControlTypeProperty, [System.Windows.Automation.ControlType]::$type))
    }
    for ($i = 0; $i -lt $seconds * 5; $i++) {
        $found = $root.FindFirst('Descendants', $condition)
        if ($found) { return $found }
        Start-Sleep -Milliseconds 200
    }
    throw "Nicht gefunden: $name"
}
function Click($name) { (Find $name).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 500 }
function Choose($list, $entry) {
    $box = Find $list -type ComboBox
    $box.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    Start-Sleep -Milliseconds 300
    (Find $entry $box -type ListItem).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 200
    $box.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse()
    Start-Sleep -Milliseconds 300
}
function Texts {
    $condition = [System.Windows.Automation.PropertyCondition]::new($auto::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    # Texte aus Vorlagen, etwa auf den Quadraten, zeigt nur die ungefilterte Ansicht. Sie enthält auch Ausgeblendetes.
    $request = [System.Windows.Automation.CacheRequest]::new()
    $request.TreeFilter = [System.Windows.Automation.Automation]::RawViewCondition
    $request.Push()
    try { $window.FindAll('Descendants', $condition) | ForEach-Object { $_.Current.Name } } finally { $request.Pop() }
}
# Die Kürzel stehen im Fensterkopf, sobald die Hardware geprüft ist.
function Wait-Title {
    for ($i = 0; $i -lt 150 -and $window.Current.Name -notmatch '\|'; $i++) { Start-Sleep -Milliseconds 200 }
    $window.Current.Name
}
function Open-App {
    $script:process = Start-Process $App -PassThru
    for ($i = 0; $i -lt 150 -and $process.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 200; $process.Refresh() }
    if ($process.MainWindowHandle -eq 0) { throw 'Kein Fenster' }
    $script:window = $auto::FromHandle($process.MainWindowHandle)
    Start-Sleep 1
}
# Zieht die Datei mit der echten Maus auf ein Quadrat.
Add-Type -Namespace Win -Name Mouse -MemberDefinition '[DllImport("user32.dll")] public static extern void mouse_event(uint flags, int x, int y, uint data, UIntPtr extra);'
function Drag-To($name, $path = $source) {
    Start-Process pwsh -ArgumentList '-NoProfile', '-STA', '-File', "`"$PSScriptRoot/ziehen.ps1`"", '-Datei', "`"$path`"" -NoNewWindow
    $root = $auto::RootElement
    Find 'Quelle' $root 40 | Out-Null
    Start-Sleep 1
    $target = (Find $name).Current.BoundingRectangle
    $x0 = 160; $y0 = 860; $x1 = [int]($target.X + $target.Width / 2); $y1 = [int]($target.Y + $target.Height / 2)
    [System.Windows.Forms.Cursor]::Position = [System.Drawing.Point]::new($x0, $y0)
    Start-Sleep -Milliseconds 300
    [Win.Mouse]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 500
    for ($i = 1; $i -le 20; $i++) {
        [System.Windows.Forms.Cursor]::Position = [System.Drawing.Point]::new($x0 + ($x1 - $x0) * $i / 20, $y0 + ($y1 - $y0) * $i / 20)
        [Win.Mouse]::mouse_event(1, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 50
    }
    if (!((Texts) -match '^Convert (1 file|files)$')) { throw 'Das Quadrat zeigt nicht, was beim Loslassen passiert' }
    Photo '3-ziehen'
    [Win.Mouse]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 500
    [System.Windows.Forms.Cursor]::Position = [System.Drawing.Point]::new(0, 0)
}
# Nur was wirklich zu sehen ist, dafür ohne die Texte auf den Quadraten.
function Visible {
    $condition = [System.Windows.Automation.PropertyCondition]::new($auto::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    $window.FindAll('Descendants', $condition) | ForEach-Object { $_.Current.Name }
}
function Wait-Text($pattern, $seconds = 15) {
    for ($i = 0; $i -lt $seconds * 5; $i++) {
        if ($found = @((Visible) -match $pattern)) { return $found[0] }
        Start-Sleep -Milliseconds 200
    }
    throw "Text fehlt: $pattern"
}
function Height { $window.Current.BoundingRectangle.Height }
function Set-Color($hex) {
    (Find 'Hex color').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($hex)
    Start-Sleep -Milliseconds 300
}
function Photo($name) {
    $screen = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $image = [System.Drawing.Bitmap]::new($screen.Width, $screen.Height)
    [System.Drawing.Graphics]::FromImage($image).CopyFromScreen($screen.Location, [System.Drawing.Point]::Empty, $screen.Size)
    $image.Save("$PWD/screenshots/$name.png")
}

Set-DisplayResolution -Width 1920 -Height 1080 -Force

# Die App muss das Logo als Symbol tragen. Oben in der Mitte ist die Kachel orange.
$color = [System.Drawing.Icon]::ExtractAssociatedIcon((Resolve-Path $App)).ToBitmap().GetPixel(16, 3)
if ($color.R -ne 255 -or $color.G -ne 136 -or $color.B -ne 0) { throw "Falsches Symbol: $color" }
$publisher = (Get-Item $App).VersionInfo
if ($publisher.CompanyName -ne 'chmee-phreekz' -or $publisher.LegalCopyright -notmatch 'chmee-phreekz') { throw "Falscher Herausgeber: $publisher" }
Write-Host "Ergebnis: Herausgeber $($publisher.CompanyName), $($publisher.LegalCopyright), Version $($publisher.ProductVersion)"

$folder = New-Item -ItemType Directory -Force "$env:TEMP/phr-ui"
$source = Join-Path $folder.FullName 'Interview.mov'
ffmpeg -v error -y -f lavfi -i testsrc2=s=640x360:d=20:r=25 -f lavfi -i sine=440:d=20 -c:v mpeg4 -c:a pcm_s16le $source

$settings = "$env:APPDATA/phr-fast-convert"
try {
    # Eine fehlerhafte Config-Datei: Hinweis im Kopf, eingebaute Werte, Datei bleibt unverändert.
    New-Item -ItemType Directory -Force $settings | Out-Null
    Set-Content "$settings/config.json" '{ "sizes": [ kaputt'
    Open-App
    if (!((Texts) -match 'config.json could not be read')) { throw 'Kein Hinweis auf die fehlerhafte Config-Datei' }
    Photo '0-config-fehler'
    if ((Get-Content "$settings/config.json") -ne '{ "sizes": [ kaputt') { throw 'Config-Datei wurde überschrieben' }
    $process.Kill(); $process.WaitForExit()
    Remove-Item "$settings/config.json"

    # Ohne Grafikkarte: Der Fensterkopf sagt es, und Superscaling rechnet auf der CPU.
    Open-App
    $title = Wait-Title
    Write-Host "Ergebnis: Fensterkopf $title"
    if ($title -ne 'phr-fast-convert  |  CPU only') { throw "Fensterkopf: $title" }
    Click 'FHD small'
    Choose 'Superscale' 'On (CPU, slow)'
    Photo '0-ohne-grafikkarte'
    Click 'Save preset'
    $picture = "$env:TEMP/phr-ui/Bild.png"
    ffmpeg -v error -y -f lavfi -i testsrc2=s=960x540 -frames:v 1 $picture
    Drag-To 'FHD small' $picture
    for ($i = 0; $i -lt 200 -and !((Texts) -match 'superscaling on the CPU'); $i++) { Start-Sleep -Milliseconds 100 }
    if (!((Texts) -match 'superscaling on the CPU')) { throw 'Kein Hinweis auf Superscaling mit der CPU' }
    for ($i = 0; $i -lt 200 -and !(Get-ChildItem "$env:TEMP/phr-ui" -Filter 'Bild_P1_*.png'); $i++) { Start-Sleep -Milliseconds 200 }
    if (!(Get-ChildItem "$env:TEMP/phr-ui" -Filter 'Bild_P1_*.png')) { throw 'Kein vergrößertes Bild' }
    $process.Kill(); $process.WaitForExit()
    Remove-Item "$settings/*.json"

    # Ab hier spielt der Test eine Grafikkarte vor. Gerechnet wird trotzdem auf der CPU.
    $env:PHR_TEST_HARDWARE = 'NVENC Vulkan DX12'
    Open-App
    if ((Wait-Title) -ne 'phr-fast-convert  |  NVENC · Vulkan · DX12') { throw "Fensterkopf: $(Wait-Title)" }
    if (!(Test-Path "$settings/config.json")) { throw 'Config-Datei wurde nicht angelegt' }
    if ((Texts) -match 'could not be read') { throw 'Hinweis ohne Grund' }
    if (!((Texts) -match '^Drop files on a preset')) { throw 'Hinweis nach dem Start fehlt' }
    Photo '1-start'
    $closed = $window.Current.BoundingRectangle.Height

    [System.Windows.Forms.Cursor]::Position = [System.Drawing.Point]::new(0, 0)
    foreach ($tile in @('FHD big', '#2F9E8F'), @('UHD normal', '#5B6EE1'), @('HD small', '#C2478D'), @('Audio MP3', '#E3C23C'), @('Original small', '#7FB3D5')) {
        Click $tile[0]; Set-Color $tile[1]; Click 'Save preset'
    }
    Click 'FHD small'; Set-Color '#FF8800'; Choose 'fps' '25'; Click 'Save preset'

    # „Nur Audio“ hat eigene Formate.
    Click 'Audio MP3'
    Choose 'Audio' 'AAC 192 kbit/s'
    Choose 'Audio' 'Opus 160 kbit/s'
    Click 'Save preset'
    if (!((Texts) -contains 'Audio Opus') -or !((Texts) -contains '1280x720@orig')) { throw 'Kurzbeschreibung stimmt nicht' }
    Click 'Audio Opus'
    Photo '1-audio'
    Choose 'Audio' 'MP3 192 kbit/s'
    Click 'Save preset'

    # Ohne Speichern verfällt eine Änderung.
    Click 'FHD small'; Choose 'Bitrate' 'Big  25 Mbit/s'; Click 'FHD small'
    if ([Math]::Abs($window.Current.BoundingRectangle.Height - $closed) -gt 1) { throw 'Einstellungen nicht geschlossen' }
    # Sie lässt sich kurz zurückholen.
    Wait-Text '^Changes to P1 not saved$' | Out-Null
    Photo '1-undo'
    Click 'Undo'
    $bitrate = (Find 'Bitrate' -type ComboBox).GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()[0].Current.Name
    if ($bitrate -ne 'Big  25 Mbit/s') { throw "Undo brachte die Änderung nicht zurück: $bitrate" }
    Click 'FHD small'
    Start-Sleep 6
    if ((Visible) -match 'not saved') { throw 'Der Hinweis bleibt stehen' }
    Click 'FHD small'
    Photo 'readme'
    if (!((Texts) -contains '8 Mbit/s AAC')) { throw 'Änderung galt ohne Speichern' }

    (Find 'Pick a color').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep 1
    Photo '2-farbe'
    (Find 'Pick a color').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Choose 'Resolution' 'Original'
    if ((Find 'Superscale' -type ComboBox).Current.IsEnabled) { throw 'Superscale ist bei „Wie Original“ wählbar' }
    Choose 'Resolution' 'UHD  3840 × 2160'
    Choose 'fps' '50'
    Choose 'Bitrate' 'Big  40 Mbit/s'
    Choose 'Denoising' 'Fast'
    Choose 'Denoising' 'Strong'
    Choose 'Superscale' 'On'
    Choose 'Superscale' 'Off'
    $list = (Find 'Denoising' -type ComboBox).GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $list.Expand(); Start-Sleep 1; Photo '2-liste'; $list.Collapse(); Start-Sleep -Milliseconds 300
    Choose 'Sharpening' 'Medium'
    Choose 'Sharpening' 'Light'
    Set-Color 'f80'
    Photo '2-einstellen'
    if ($window.Current.BoundingRectangle.Height -le $closed) { throw 'Einstellungen nicht sichtbar' }
    Click 'Save preset'

    Drag-To 'UHD big'
    Find 'Cancel' | Out-Null
    for ($i = 0; $i -lt 300 -and !($time = (Texts) -match '^\d+:\d\d / \d+:\d\d$'); $i++) { Start-Sleep -Milliseconds 100 }
    if (!$time) { throw 'Keine Restzeit' }
    Write-Host "Ergebnis: Anzeige $time"
    for ($i = 0; $i -lt 100 -and ($bars = @((Texts) -match '^\d+\s?%$')).Count -ne 4; $i++) { Start-Sleep -Milliseconds 100 }
    if ($bars.Count -ne 4) { throw 'Balken D, C, E ohne Werte' }
    foreach ($value in '1/1', 'Interview.mov', '640x360', 'MPEG-4', 'SDR', 'PCM') { if (!((Texts) -contains $value)) { throw "Angabe fehlt: $value" } }
    Write-Host "Ergebnis: D, C, E $bars"
    Photo '3-fortschritt'
    for ($i = 0; $i -lt 960 -and !($output = Get-ChildItem $folder -Filter 'Interview_P1_*.mp4'); $i++) { Start-Sleep -Milliseconds 250 }
    if (!$output) { throw 'Keine Ausgabedatei' }
    # Das Ergebnis bleibt stehen, bis man es schließt, und führt zur Datei.
    Start-Sleep 5
    Wait-Text '^1 file done$' | Out-Null
    Wait-Text ' → ' | Out-Null
    if (!((Visible) -contains $output[0].Name)) { throw 'Name der neuen Datei fehlt' }
    Photo '4-fertig'
    Click "Show in folder: $($output[0].Name)"
    for ($i = 0; $i -lt 100 -and !($explorer = $auto::RootElement.FindAll('Children', [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.ClassName -eq 'CabinetWClass' } | Select-Object -First 1); $i++) { Start-Sleep -Milliseconds 200 }
    if ("$($explorer.Current.Name)" -notmatch '^phr-ui') { throw "Ordner nicht geöffnet: $($explorer.Current.Name)" }
    # Ob die Datei markiert ist, lässt sich hier nicht prüfen: Auf dem Testrechner markiert auch „explorer /select“ nichts.
    Start-Sleep 2
    Photo '4-ordner'
    $explorer.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    Start-Sleep 1
    Click 'Close'
    $stream = ffprobe -v error -show_entries stream=codec_name,width,height,r_frame_rate -of csv=p=0 $output[0].FullName
    Write-Host "Ergebnis: $($output[0].Name) $stream"
    if ("$stream" -ne 'h264,3840,2160,50/1 aac,0/0') { throw "Unerwartet: $stream" }

    if ([Math]::Abs((Height) - $closed) -gt 1) { throw 'Unterer Bereich ist noch sichtbar' }
    $saved = Get-Content "$env:APPDATA/phr-fast-convert/presets.json" -Raw | ConvertFrom-Json
    if ($saved[0].Target -ne 'Uhd' -or $saved[0].Quality -ne 'Big' -or $saved[0].FrameRate -ne 'Fps50' -or $saved[0].Color -ne '#FF8800' -or $saved[0].Denoise -ne 'Strong' -or $saved[0].Superscale -or $saved[0].Sharpen -ne 'Light') { throw 'Preset nicht gespeichert' }

    # Ein Ordner mit einer kaputten Datei und einem langen Namen: der Fehler steht in der Liste.
    $several = New-Item -ItemType Directory -Force "$env:TEMP/phr-ui-ordner"
    Set-Content "$several/a kaputt.mov" 'kein Video'
    # Das zweite Video ist HDR. Ohne 10 Bit rechnet die App es nach SDR um und zeigt das an.
    ffmpeg -v error -y -stream_loop 9 -i $source -t 20 -vf 'scale=out_color_matrix=bt709,setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709,zscale=t=linear:npl=203,format=gbrpf32le,zscale=t=smpte2084:p=bt2020:m=bt2020nc:r=tv:npl=203,format=yuv420p10le' -c:v libx265 -x265-params log-level=error -c:a copy "$several/b $('sehr langer Dateiname ' * 7).mov"
    if ($LASTEXITCODE -ne 0) { throw 'HDR-Testvideo fehlt' }
    # Der Testrechner hat keine Grafikkarte: Die App nimmt die CPU und sagt es.
    Click 'HD small'; Choose 'Codec' 'x265 10-bit'; Choose 'Codec' 'x265 8-bit'; Choose 'Encoder' 'GPU'; Choose 'Resolution' 'Original'; Choose 'Bitrate' 'Normal  7–30 Mbit/s'; Photo '4-codec'; Choose 'Resolution' 'HD  1280 × 720'; Choose 'Bitrate' 'Small  5 Mbit/s'; Click 'Save preset'
    if (!((Texts) -match '^GPU.x265')) { throw 'GPU steht nicht auf dem Knopf' }
    Drag-To 'HD small' $several.FullName
    for ($i = 0; $i -lt 300 -and !((Texts) -match '^\d+:\d\d / \d+:\d\d$'); $i++) { Start-Sleep -Milliseconds 100 }
    $shown = Texts
    if (!($shown -contains '2/2')) { throw 'Position fehlt' }
    if (!($shown -match '^No suitable GPU encoder')) { throw 'Kein Hinweis auf die CPU' }
    if (!($shown -contains 'HDR → SDR')) { throw 'Kein Hinweis auf die Umrechnung von HDR' }
    if (!($shown -contains '1280x720@25p')) { throw 'Echte Bildrate fehlt auf dem Knopf' }
    if (!($shown -contains 'a kaputt.mov')) { throw 'Die fehlgeschlagene Datei fehlt in der Liste' }
    Photo '5-mehrere'
    Wait-Text '^1 done, 1 failed$' 120 | Out-Null
    Start-Sleep 1
    Photo '6-fehler'
    Click 'Try again: a kaputt.mov'
    Wait-Text '^1 done, 1 failed$' 30 | Out-Null
    Click 'Close'

    # Warteschlange: entfernen und zurückholen, Fortschritt neben den Einstellungen, Nachfrage beim Abbrechen.
    $queue = New-Item -ItemType Directory -Force "$env:TEMP/phr-ui-reihe"
    Copy-Item $source "$queue/Drone.mov"
    ffmpeg -v error -y -f lavfi -i sine=440:d=20 "$queue/Podcast.wav"
    Drag-To 'UHD big'
    Drag-To 'HD small' $queue.FullName
    if (@((Visible) -eq 'Waiting').Count -ne 2) { throw 'Wartende Dateien fehlen' }
    Wait-Text '^(8|9|[1-4]\d)%$' 90 | Out-Null
    Photo '7-warteschlange'
    Click 'Remove: Drone.mov'
    if (@((Visible) -eq 'Waiting').Count -ne 1) { throw 'Datei nicht entfernt' }
    Click 'Undo'
    if (@((Visible) -eq 'Waiting').Count -ne 2) { throw 'Datei nicht zurückgeholt' }
    Click 'FHD big'
    Wait-Text '^Interview.mov, 2 waiting$' | Out-Null
    Photo '7-nebenbei'
    Click 'Back to the progress'
    Click 'Cancel'
    Wait-Text '^Stop Interview.mov and 2 waiting\?$' | Out-Null
    Photo '7-nachfrage'
    Click 'Keep going'
    if ((Visible) -match '^Stop Interview') { throw 'Die Frage bleibt stehen' }
    Click 'Cancel'
    Click 'Stop'
    for ($i = 0; $i -lt 50 -and [Math]::Abs((Height) - $closed) -gt 1; $i++) { Start-Sleep -Milliseconds 200 }
    if ([Math]::Abs((Height) - $closed) -gt 1) { throw 'Nach dem Abbrechen ist noch etwas sichtbar' }
    if (@(Get-ChildItem $folder -Filter 'Interview_P1_*.mp4').Count -ne 1) { throw 'Die halbe Datei wurde nicht gelöscht' }

    # Dasselbe Preset über die Kommandozeile, mit den eben in der App gespeicherten Einstellungen.
    & $App --list
    $result = & $App --preset 1 $source
    if ($LASTEXITCODE -ne 0) { throw "Kommandozeile endete mit $LASTEXITCODE" }
    $stream = ffprobe -v error -show_entries stream=codec_name,width,height,r_frame_rate -of csv=p=0 $result
    Write-Host "Ergebnis: Kommandozeile $(Split-Path $result -Leaf) $stream"
    if ("$stream" -ne 'h264,3840,2160,50/1 aac,0/0') { throw "Unerwartet: $stream" }

    # PowerShell und Batch-Dateien müssen auf das Ende warten und Rückgabewert und Fehlertext bekommen.
    & $App --preset 9 $source 2>$null
    if ($LASTEXITCODE -ne 2) { throw "PowerShell bekam $LASTEXITCODE statt 2" }
    $batch = Join-Path $folder.FullName 'probe.cmd'
    "@`"$((Resolve-Path $App).Path)`" --preset 1 fehlt.mov 2>&1`r`n@echo Code %errorlevel%" | Set-Content $batch -Encoding utf8NoBOM
    $text = & cmd /c $batch
    if ("$text" -notmatch 'not found.*1$') { throw "Batch-Datei bekam: $text" }
}
catch { Photo 'fehler'; Write-Host "Zu sehen: $((Visible) -join ' | ')"; throw }
finally { if (!$process.HasExited) { $process.Kill() } }
