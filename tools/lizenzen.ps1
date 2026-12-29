# Legt die Lizenzen aller mitgelieferten Bestandteile in das fertige Paket. Fehlt eine, bricht der Bau ab.
param([Parameter(Mandatory)][string]$Ziel)
$ErrorActionPreference = 'Stop'
$pakete = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }
$ordner = New-Item -ItemType Directory -Force (Join-Path $Ziel 'licenses')

function Kopiere($paket, $datei, $name) {
    # Die neueste Fassung im Paketordner ist die, die gerade eingebaut wurde.
    $quelle = Get-ChildItem (Join-Path $pakete $paket) -Directory | Sort-Object LastWriteTime | Select-Object -Last 1
    Copy-Item (Join-Path $quelle.FullName $datei) (Join-Path $ordner $name)
}
Kopiere 'microsoft.ml.onnxruntime.directml' 'LICENSE' 'ONNX-Runtime.txt'
Kopiere 'microsoft.ml.onnxruntime.directml' 'ThirdPartyNotices.txt' 'ONNX-Runtime-ThirdParty.txt'
Kopiere 'microsoft.ai.directml' 'LICENSE.txt' 'DirectML.txt'
Kopiere 'microsoft.ai.directml' 'ThirdPartyNotices.txt' 'DirectML-ThirdParty.txt'
Kopiere 'microsoft.netcore.app.runtime.win-x64' 'LICENSE.TXT' 'dotnet.txt'
Kopiere 'microsoft.netcore.app.runtime.win-x64' 'THIRD-PARTY-NOTICES.TXT' 'dotnet-ThirdParty.txt'
Kopiere 'microsoft.windowsdesktop.app.runtime.win-x64' 'LICENSE' 'dotnet-WPF.txt'

$projekt = Split-Path $PSScriptRoot
Copy-Item (Join-Path $projekt 'LICENSE') (Join-Path $ordner 'phr-fast-convert.txt')
Copy-Item (Join-Path $projekt 'src/PhrFastConvert.Core/Models/LICENSE-Real-ESRGAN.txt') (Join-Path $ordner 'Real-ESRGAN.txt')
Copy-Item (Join-Path $Ziel 'ffmpeg/LICENSE.txt') (Join-Path $ordner 'FFmpeg-GPL.txt')

$version = (& (Join-Path $Ziel 'ffmpeg/ffmpeg.exe') -version)[0]
if ($version -notmatch '-g([0-9a-f]{7,})') { throw "Unbekannte FFmpeg-Version: $version" }
@"
$version

FFmpeg and the libraries it contains (including x264) are licensed under the GNU General Public License, see LICENSE.txt.

Source code of FFmpeg: https://github.com/FFmpeg/FFmpeg/tree/$($Matches[1])
Build scripts with the sources and versions of all libraries: https://github.com/BtbN/FFmpeg-Builds
"@ | Set-Content -Encoding utf8 (Join-Path $Ziel 'ffmpeg/SOURCE.txt')

Get-ChildItem $ordner | ForEach-Object { "Lizenz: $($_.Name) $($_.Length)" }
Get-Content (Join-Path $Ziel 'ffmpeg/SOURCE.txt')
