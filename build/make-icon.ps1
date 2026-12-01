<#
.SYNOPSIS
  Génère src\BrowserRouter\app.ico (16 à 256 px) : un nœud qui se divise en trois branches de couleur.
  Windows exige une icône valide pour afficher BrowserRouter dans Paramètres > Applications par défaut.
  À relancer seulement pour changer le dessin ; l'icône générée est versionnée.
#>
#Requires -Version 7
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path $PSScriptRoot -Parent
$output = Join-Path $root 'src\BrowserRouter\app.ico'
$sizes = 16, 24, 32, 48, 64, 128, 256

function New-IconPng([int]$Size) {
    $bitmap = [System.Drawing.Bitmap]::new($Size, $Size)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    # Fond : carré arrondi bleu
    $radius = [Math]::Max(2, $Size * 0.22)
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = $radius * 2
    $path.AddArc(0, 0, $d, $d, 180, 90)
    $path.AddArc($Size - $d - 1, 0, $d, $d, 270, 90)
    $path.AddArc($Size - $d - 1, $Size - $d - 1, $d, $d, 0, 90)
    $path.AddArc(0, $Size - $d - 1, $d, $d, 90, 90)
    $path.CloseFigure()
    $g.FillPath([System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 26, 115, 232)), $path)

    # Routage : un point d'entrée, trois sorties (rouge, jaune, vert)
    $width = [Math]::Max(1.5, $Size * 0.075)
    $white = [System.Drawing.Pen]::new([System.Drawing.Color]::White, $width)
    $white.StartCap = $white.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $start = [System.Drawing.PointF]::new($Size * 0.24, $Size * 0.5)
    $fork = [System.Drawing.PointF]::new($Size * 0.45, $Size * 0.5)
    $g.DrawLine($white, $start, $fork)
    $colors = @(
        [System.Drawing.Color]::FromArgb(255, 234, 67, 53),
        [System.Drawing.Color]::FromArgb(255, 251, 188, 5),
        [System.Drawing.Color]::FromArgb(255, 52, 168, 83)
    )
    $ends = @(0.27, 0.5, 0.73)
    $dot = [Math]::Max(3, $Size * 0.16)
    for ($i = 0; $i -lt 3; $i++) {
        $end = [System.Drawing.PointF]::new($Size * 0.72, $Size * $ends[$i])
        $g.DrawLine($white, $fork, $end)
        $g.FillEllipse([System.Drawing.SolidBrush]::new($colors[$i]), $end.X - $dot / 2, $end.Y - $dot / 2, $dot, $dot)
    }
    $g.FillEllipse([System.Drawing.Brushes]::White, $start.X - $dot / 2, $start.Y - $dot / 2, $dot, $dot)

    $stream = [System.IO.MemoryStream]::new()
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bitmap.Dispose()
    return , $stream.ToArray()
}

# Format ICO : en-tête + répertoire + images PNG (accepté depuis Windows Vista).
$images = foreach ($s in $sizes) { , (New-IconPng $s) }
$writer = [System.IO.BinaryWriter]::new([System.IO.File]::Create($output))
try {
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]; $data = $images[$i]
        $writer.Write([byte]($s -band 0xFF)); $writer.Write([byte]($s -band 0xFF))   # 256 -> 0
        $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$data.Length); $writer.Write([uint32]$offset)
        $offset += $data.Length
    }
    foreach ($data in $images) { $writer.Write($data) }
}
finally {
    $writer.Dispose()
}
'{0} ({1:N0} octets)' -f $output, (Get-Item $output).Length
