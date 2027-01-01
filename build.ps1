# Builds YTdwn.exe with the C# compiler that ships with Windows, then the installer if Inno Setup is present.
param([switch]$Installer)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$src = Join-Path $root 'src'
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"

# Icon: teal rounded square with a white down arrow, drawn at each size Windows asks for.
Add-Type -AssemblyName System.Drawing
$pngs = foreach ($s in 16, 24, 32, 48, 64, 256) {
    $b = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'
    $r = [single]($s * 0.44)
    $e = [single]($s - $r)
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddArc(0, 0, $r, $r, 180, 90); $p.AddArc($e, 0, $r, $r, 270, 90)
    $p.AddArc($e, $e, $r, $r, 0, 90); $p.AddArc(0, $e, $r, $r, 90, 90)
    $p.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(20, 96, 107))), $p)
    $pts = foreach ($q in @(0.41, 0.18), @(0.59, 0.18), @(0.59, 0.42), @(0.76, 0.42), @(0.5, 0.68), @(0.24, 0.42), @(0.41, 0.42)) {
        New-Object Drawing.PointF ([single]($q[0] * $s)), ([single]($q[1] * $s))
    }
    $g.FillPolygon([Drawing.Brushes]::White, [Drawing.PointF[]]$pts)
    $g.FillRectangle([Drawing.Brushes]::White, [single](0.24 * $s), [single](0.75 * $s), [single](0.52 * $s), [single](0.08 * $s))
    $g.Dispose()
    $m = New-Object IO.MemoryStream
    $b.Save($m, [Drawing.Imaging.ImageFormat]::Png)
    [pscustomobject]@{ Size = $s; Data = $m.ToArray() }
}
$ico = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $ico
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($i in $pngs) {
    $d = [byte]($i.Size % 256)
    $w.Write($d); $w.Write($d); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$i.Data.Length); $w.Write([uint32]$offset)
    $offset += $i.Data.Length
}
foreach ($i in $pngs) { $w.Write([byte[]]$i.Data) }
[IO.File]::WriteAllBytes("$src\app.ico", $ico.ToArray())

& "$fx\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ /warn:4 "/out:$root\YTdwn.exe" `
    "/win32icon:$src\app.ico" "/win32manifest:$src\app.manifest" `
    "/resource:$src\MainWindow.xaml,MainWindow.xaml" "/resource:$src\app.ico,app.ico" `
    "/lib:$fx,$fx\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll `
    /r:System.Xaml.dll /r:System.Web.Extensions.dll /r:UIAutomationTypes.dll `
    "$src\App.cs" "$src\Engine.cs" "$src\Theme.cs"
if ($LASTEXITCODE -ne 0) { throw 'Compile failed' }
Write-Output "Built $root\YTdwn.exe"

if ($Installer) {
    $iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe"
    & $iscc /Qp "$root\installer.iss"
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed' }
}
