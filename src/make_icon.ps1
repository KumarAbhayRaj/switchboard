# Draws the app icon (wide MSI screen + standing Lenovo screen) and writes src\app.ico.
# Run once after changing the design: pwsh -File src\make_icon.ps1
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot 'app.ico'
$sizes = 16, 24, 32, 48, 64, 256

function New-Frame([int]$s) {
    $bmp = New-Object Drawing.Bitmap $s, $s
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([Drawing.Color]::Transparent)
    $k = $s / 256.0

    # Background: dark rounded square
    $r = 56 * $k
    $bg = New-Object Drawing.Drawing2D.GraphicsPath
    $bg.AddArc(0, 0, 2*$r, 2*$r, 180, 90); $bg.AddArc($s-2*$r-1, 0, 2*$r, 2*$r, 270, 90)
    $bg.AddArc($s-2*$r-1, $s-2*$r-1, 2*$r, 2*$r, 0, 90); $bg.AddArc(0, $s-2*$r-1, 2*$r, 2*$r, 90, 90)
    $bg.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(24,24,24))), $bg)

    $w = [Math]::Max(1.5, 14 * $k)
    $ink = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(236,236,236)), $w
    $green = [Drawing.Color]::FromArgb(74,222,128)

    # Wide screen (MSI), filled green = the active one
    $g.FillRectangle((New-Object Drawing.SolidBrush $green), [single](40*$k), [single](78*$k), [single](124*$k), [single](76*$k))
    $g.DrawRectangle($ink, [single](40*$k), [single](78*$k), [single](124*$k), [single](76*$k))
    $g.DrawLine($ink, [single](102*$k), [single](154*$k), [single](102*$k), [single](182*$k))
    $g.DrawLine($ink, [single](74*$k), [single](184*$k), [single](130*$k), [single](184*$k))

    # Standing screen (Lenovo)
    $g.DrawRectangle($ink, [single](180*$k), [single](60*$k), [single](48*$k), [single](112*$k))
    $g.DrawLine($ink, [single](204*$k), [single](172*$k), [single](204*$k), [single](190*$k))
    $g.DrawLine($ink, [single](188*$k), [single](192*$k), [single](220*$k), [single](192*$k))

    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return ,$ms.ToArray()
}

# ICO file: header, one directory entry per size, then the PNG data
$frames = $sizes | ForEach-Object { ,(New-Frame $_) }
$fs = [IO.File]::Create($out); $bw = New-Object IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = $frames[$i]
    $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$d.Length); $bw.Write([uint32]$offset)
    $offset += $d.Length
}
foreach ($d in $frames) { $bw.Write($d) }
$bw.Close()
"Wrote $out"
