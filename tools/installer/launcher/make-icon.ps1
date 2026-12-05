# Dibuja el icono del instalador (setup.ico): dos agujas blancas cruzadas (el coop) y un hilo rojo sobre fondo oscuro.
# Dibujo propio, sin arte del juego. Guarda un .ico con las medidas 256, 48, 32 y 16 (cada una como PNG dentro).
# Uso: powershell -ExecutionPolicy Bypass -File tools/installer/launcher/make-icon.ps1 [-Preview <png>]
param([string]$Preview)
Add-Type -AssemblyName System.Drawing

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 256.0

    # Fondo: cuadrado redondeado azul muy oscuro
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = 56 * $s; $m = 8 * $s; $w = $size - 2 * $m
    $path.AddArc($m, $m, $r, $r, 180, 90)
    $path.AddArc($m + $w - $r, $m, $r, $r, 270, 90)
    $path.AddArc($m + $w - $r, $m + $w - $r, $r, $r, 0, 90)
    $path.AddArc($m, $m + $w - $r, $r, $r, 90, 90)
    $path.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 21, 26, 43))), $path)

    # Hilo rojo: una curva que cruza por detrás de las agujas
    $thread = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 205, 52, 74)), ([Math]::Max(1.5, 14 * $s))
    $thread.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $thread.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $g.DrawBezier($thread, 40 * $s, 186 * $s, 96 * $s, 120 * $s, 160 * $s, 236 * $s, 216 * $s, 150 * $s)

    # Dos agujas cruzadas: cuerpo blanco que acaba en punta y ojo abierto arriba
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 238, 240, 246))
    foreach ($angle in @(-38, 38)) {
        $state = $g.Save()
        $g.TranslateTransform(128 * $s, 128 * $s)
        $g.RotateTransform($angle)
        $needle = New-Object System.Drawing.Drawing2D.GraphicsPath
        $needle.AddPolygon(@(
            (New-Object System.Drawing.PointF (0), (100 * $s)),
            (New-Object System.Drawing.PointF (-11 * $s), (-70 * $s)),
            (New-Object System.Drawing.PointF (11 * $s), (-70 * $s))))
        $needle.AddEllipse(-15 * $s, -104 * $s, 30 * $s, 42 * $s)
        $g.FillPath($white, $needle)
        $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 21, 26, 43))),
            -6 * $s, -96 * $s, 12 * $s, 24 * $s)
        $g.Restore($state)
    }

    $g.Dispose()
    return $bmp
}

$sizes = @(256, 48, 32, 16)
$images = @()
foreach ($size in $sizes) {
    $bmp = New-IconBitmap $size
    if ($Preview -and $size -eq 256) { $bmp.Save($Preview, [System.Drawing.Imaging.ImageFormat]::Png) }
    $stream = New-Object System.IO.MemoryStream
    $bmp.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $images += , $stream.ToArray()
    $bmp.Dispose()
}

# Formato ICO: cabecera, una entrada por medida y los PNG detrás
$out = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $out
$writer.Write([UInt16]0); $writer.Write([UInt16]1); $writer.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([Byte]$dim); $writer.Write([Byte]$dim); $writer.Write([Byte]0); $writer.Write([Byte]0)
    $writer.Write([UInt16]1); $writer.Write([UInt16]32)
    $writer.Write([UInt32]$images[$i].Length); $writer.Write([UInt32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write($image) }
$writer.Flush()
$target = Join-Path $PSScriptRoot "setup.ico"
[System.IO.File]::WriteAllBytes($target, $out.ToArray())
"setup.ico: $($sizes -join ', ') px"
