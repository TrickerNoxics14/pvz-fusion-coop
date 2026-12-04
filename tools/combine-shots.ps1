<#
.SYNOPSIS
  Arrange 2-4 screenshots in a 2x2 grid, each tile labelled with its copy id (file name stem, e.g. P1.png -> P1).
  Usage: pwsh -NoProfile -File tools/combine-shots.ps1 -Inputs a.png,b.png,c.png,d.png -Out grid.png
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$Inputs,
    [Parameter(Mandatory)][string]$Out,
    [string[]]$Labels
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$files = @($Inputs | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim('"', "'", ' ') } | Where-Object { $_ })
if ($files.Count -lt 2 -or $files.Count -gt 4) { throw "need 2 to 4 inputs, got $($files.Count)" }
if (-not $Labels) { $Labels = $files | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) } }

$imgs = @($files | ForEach-Object { [System.Drawing.Image]::FromFile((Resolve-Path -LiteralPath $_).Path) })
try {
    $tw = [int]($imgs | ForEach-Object { $_.Width }  | Measure-Object -Maximum).Maximum
    $th = [int]($imgs | ForEach-Object { $_.Height } | Measure-Object -Maximum).Maximum
    $rows = if ($imgs.Count -gt 2) { 2 } else { 1 }
    $bmp = New-Object System.Drawing.Bitmap ($tw * 2), ($th * $rows)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Black)
    $font = New-Object System.Drawing.Font 'Segoe UI', 28, ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
    $shadow = [System.Drawing.Brushes]::Black
    $fg = [System.Drawing.Brushes]::Yellow
    for ($i = 0; $i -lt $imgs.Count; $i++) {
        $x = ($i % 2) * $tw; $y = [int][math]::Floor($i / 2) * $th
        $g.DrawImage($imgs[$i], $x, $y, $imgs[$i].Width, $imgs[$i].Height)
        $g.DrawString($Labels[$i], $font, $shadow, ($x + 12), ($y + 10))
        $g.DrawString($Labels[$i], $font, $fg, ($x + 10), ($y + 8))
    }
    $g.Dispose()
    $outFull = [IO.Path]::GetFullPath($Out)
    $bmp.Save($outFull, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Host "wrote $outFull"
} finally { $imgs | ForEach-Object { $_.Dispose() } }
