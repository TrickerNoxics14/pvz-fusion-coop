<#
.SYNOPSIS
  Build FusionMP (Release) and copy FusionMP.dll (+ .pdb) into each test copy's Mods folder.
#>
[CmdletBinding()]
param(
    [string[]]$Copies = @('P1', 'P2', 'P3', 'P4', 'P5', 'P6'),
    [string]$Root = $(if ($env:FUSIONMP_TEST_ROOT) { $env:FUSIONMP_TEST_ROOT } else { 'C:\Games\PvZF_MP' })
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

& dotnet build (Join-Path $repo 'src\FusionMP') -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed (exit $LASTEXITCODE)" }

$out = Join-Path $repo 'src\FusionMP\bin\Release\net6.0'
foreach ($c in ($Copies | ForEach-Object { $_ -split ',' } | Where-Object { $_ })) {
    $mods = Join-Path $Root "$c\Mods"
    if (-not (Test-Path -LiteralPath $mods)) { throw "Mods folder not found: $mods" }
    Copy-Item -LiteralPath (Join-Path $out 'FusionMP.dll') -Destination $mods -Force
    $pdb = Join-Path $out 'FusionMP.pdb'
    if (Test-Path -LiteralPath $pdb) { Copy-Item -LiteralPath $pdb -Destination $mods -Force }
    Write-Host "$c deployed -> $mods"
}
