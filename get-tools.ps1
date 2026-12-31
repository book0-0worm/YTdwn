# Downloads the programs YTdwn is packaged with into tools\, checking each against a pinned SHA-256.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$tools = Join-Path $PSScriptRoot 'tools'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('ytdwn-tools-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $tools, $temp | Out-Null

$downloads = @(
    @{ Url = 'https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe'
       Hash = '4ecf269cf8d492df9a1e5c8b52658a2b531bb18cb7739045229707fa3d8c76b6'; Files = @() }
    @{ Url = 'https://github.com/denoland/deno/releases/download/v2.9.10/deno-x86_64-pc-windows-msvc.zip'
       Hash = 'a450f28de01bcad49005eb4a1963883e871c19a0a1f642292882e5d079f3482d'; Files = 'deno.exe' }
    @{ Url = 'https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip'
       Hash = 'b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd'; Files = 'ffmpeg.exe', 'ffprobe.exe' }
)
try {
    foreach ($d in $downloads) {
        $name = $d.Url.Split('/')[-1]
        $file = Join-Path $temp $name
        Write-Output "Downloading $name"
        curl.exe -sSL --fail -o $file $d.Url
        if ($LASTEXITCODE -ne 0) { throw "Could not download $name" }
        if ((Get-FileHash $file -Algorithm SHA256).Hash -ne $d.Hash) { throw "Checksum mismatch: $name" }
        if ($d.Files.Count -eq 0) { Copy-Item $file $tools -Force; continue }
        $zip = [IO.Compression.ZipFile]::OpenRead($file)
        try {
            foreach ($want in $d.Files) {
                $entry = $zip.Entries | Where-Object { $_.Name -eq $want } | Select-Object -First 1
                if (-not $entry) { throw "$want is missing from $name" }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $tools $want), $true)
            }
        } finally { $zip.Dispose() }
    }
    Write-Output "Tools are ready in $tools"
} finally {
    Remove-Item -LiteralPath $temp -Recurse -Force
}
