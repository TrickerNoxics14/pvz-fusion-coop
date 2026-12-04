<#
.SYNOPSIS
  Builds the four test copies P1..P4 of PvZ Fusion in C:\Games\PvZF_MP.
  Extracts "Game Files/" from the Multi-lang zip once into _base (skipped if _base is already
  verified), mirrors _base to P1..P4 with robocopy /MIR, writes UserData\FusionMP\testcopy.json
  and verifies each copy's GameAssembly.dll SHA-256. Exit 1 on any failure.
  Never touches the owner's save or C:\Games\PvZFusion_CoopTest*.
#>
[CmdletBinding()]
param(
    [string]$Zip = (Join-Path (Split-Path $PSScriptRoot -Parent) 'PvZ.Fusion.Multi-lang.4.0.5.2.Alpha.by.Blooms.zip')
)
$ErrorActionPreference = 'Stop'

$Root     = 'C:\Games\PvZF_MP'
$Base     = Join-Path $Root '_base'
$Marker   = Join-Path $Base '.extract-complete'
$ExpHash  = '48096B917EE6AAF6E35C95C98E666A4399A9E0C3D5ADBAB727CEE941ECCF2D42'
$Prefix   = 'Game Files/'
$Windows  = @{ P1 = @(0,0,960,540); P2 = @(960,0,960,540); P3 = @(0,540,960,540); P4 = @(960,540,960,540) }

function Fail([string]$msg) { Write-Host "ERROR: $msg" -ForegroundColor Red; exit 1 }
function Test-Hash([string]$dir) {
    $dll = Join-Path $dir 'GameAssembly.dll'
    return (Test-Path -LiteralPath $dll) -and ((Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash -eq $ExpHash)
}

New-Item -ItemType Directory -Force -Path $Root | Out-Null

# ---- _base ----
$baseOk = (Test-Path -LiteralPath $Marker) -and (Test-Path -LiteralPath (Join-Path $Base 'PlantsVsZombiesRH.exe')) -and (Test-Hash $Base)
if ($baseOk) {
    Write-Host '_base already complete and verified, skipping extraction'
} else {
    if (-not (Test-Path -LiteralPath $Zip)) { Fail "Zip not found: $Zip" }
    if (Test-Path -LiteralPath $Base) { Remove-Item -LiteralPath $Base -Recurse -Force }
    New-Item -ItemType Directory -Path $Base | Out-Null
    Write-Host "Extracting $Prefix from zip into _base ..."
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $baseFull = [IO.Path]::GetFullPath($Base).TrimEnd('\') + '\'
    $archive = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        foreach ($e in $archive.Entries) {
            if (-not $e.FullName.StartsWith($Prefix)) { continue }
            $rel = $e.FullName.Substring($Prefix.Length)
            if ($rel.Length -eq 0) { continue }
            $target = [IO.Path]::GetFullPath((Join-Path $Base $rel))
            if (-not $target.StartsWith($baseFull, [StringComparison]::OrdinalIgnoreCase)) { Fail "Unsafe zip entry: $($e.FullName)" }
            if ($e.FullName.EndsWith('/')) { New-Item -ItemType Directory -Force -Path $target | Out-Null; continue }
            New-Item -ItemType Directory -Force -Path (Split-Path $target -Parent) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $target, $true)
        }
    } finally { $archive.Dispose() }
    if (-not (Test-Path -LiteralPath (Join-Path $Base 'PlantsVsZombiesRH.exe'))) { Fail '_base\PlantsVsZombiesRH.exe missing after extraction' }
    if (-not (Test-Hash $Base)) { Fail '_base GameAssembly.dll hash mismatch after extraction' }
    Set-Content -LiteralPath $Marker -Value (Get-Date -Format o)
    Write-Host '_base extracted and verified'
}

# ---- copies ----
$failed = $false
foreach ($id in 'P1','P2','P3','P4') {
    $dir = Join-Path $Root $id
    # /MIR makes the copy identical to _base: it DELETES whatever _base does not have, including Mods\FusionMP.dll and
    # UserData\FusionMP\TestSave, so run deploy.ps1 after this and before launch.ps1 (which refuses a copy without the
    # mod). Only the copy's log folder is left alone (/XD); testcopy.json is rewritten below.
    & robocopy.exe $Base $dir /MIR /XF .extract-complete /XD (Join-Path $dir 'UserData\FusionMP\logs') /NFL /NDL /NJH /NJS /NP /MT:8 | Out-Null
    if ($LASTEXITCODE -ge 8) { Write-Host "$id FAILED (robocopy exit $LASTEXITCODE)"; $failed = $true; continue }

    $cfgDir = Join-Path $dir 'UserData\FusionMP'
    New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null
    $cfg = [ordered]@{ id = $id; window = $Windows[$id]; mute = ($id -ne 'P1') }
    ($cfg | ConvertTo-Json -Compress) | Set-Content -LiteralPath (Join-Path $cfgDir 'testcopy.json') -Encoding ASCII

    if (Test-Hash $dir) {
        $gb = [math]::Round(((Get-ChildItem -LiteralPath $dir -Recurse -File -Force | Measure-Object Length -Sum).Sum) / 1GB, 2)
        Write-Host "$id OK ($gb GB)"
    } else {
        Write-Host "$id FAILED (GameAssembly.dll hash mismatch)"; $failed = $true
    }
}
if ($failed) { exit 1 }
exit 0
