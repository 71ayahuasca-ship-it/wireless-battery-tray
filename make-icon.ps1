# Draws the battery icon at several sizes and writes app.ico (PNG-in-ICO, Windows Vista+)
Add-Type -AssemblyName System.Drawing
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($sz in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $sz, $sz
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $k = $sz / 32.0
    $green = [System.Drawing.Color]::FromArgb(90, 200, 120)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(235, 235, 235)), ([Math]::Max(1.5, 2.4 * $k))
    $g.DrawRectangle($pen, 2 * $k, 7 * $k, 25 * $k, 18 * $k)
    $wb = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(235, 235, 235))
    $g.FillRectangle($wb, 28 * $k, 12 * $k, 3 * $k, 8 * $k)
    $gb = New-Object System.Drawing.SolidBrush $green
    $g.FillRectangle($gb, 5 * $k, 10 * $k, 13 * $k, 12 * $k)
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    , $ms.ToArray()
}
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $d = $pngs[$i]
    $w.Write([byte]($sz % 256)); $w.Write([byte]($sz % 256)); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$d.Length); $w.Write([uint32]$offset)
    $offset += $d.Length
}
foreach ($d in $pngs) { $w.Write($d) }
[System.IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'app.ico'), $out.ToArray())
