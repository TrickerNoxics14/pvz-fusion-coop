<#
.SYNOPSIS
  Safety net for the owner's real PvZ Fusion save (files + registry key).
  -Backup          copy the save folder and export the registry key to a timestamped folder
  -Snapshot        record file hashes + registry values (rotates and keeps the previous snapshot)
  -Compare         compare the current state with the snapshot; exit 0 unchanged, 1 changed
  -RestoreRegistry replace the registry key with the snapshot .reg (pre-restore export is kept)
  -RegKey / -StateDir / -SaveDir / -SnapshotFile redirect everything (used for self-tests and by launch.ps1).
#>
[CmdletBinding()]
param(
    [switch]$Backup,
    [switch]$Snapshot,
    [switch]$Compare,
    [switch]$RestoreRegistry,
    [switch]$Force,
    [string]$RegKey       = 'HKCU\Software\LanPiaoPiao\PlantsVsZombiesRH',
    [string]$StateDir     = 'C:\Games\PvZF_MP',
    [string]$SaveDir      = (Join-Path $env:USERPROFILE 'AppData\LocalLow\LanPiaoPiao\PlantsVsZombiesRH'),
    [string]$SnapshotFile
)
$ErrorActionPreference = 'Stop'

$DefaultRegKey   = 'HKCU\Software\LanPiaoPiao\PlantsVsZombiesRH'
$DefaultStateDir = 'C:\Games\PvZF_MP'
$RegFull      = $RegKey -replace '^HKCU\\', 'HKEY_CURRENT_USER\'
$RegPsPath    = 'Registry::' + $RegFull
$ManifestFile = Join-Path $StateDir 'owner-save-manifest.json'
$RegSnapJson  = Join-Path $StateDir 'owner-registry-values.json'
$InfoFile     = Join-Path $StateDir 'registry-snapshot-info.json'
$DefaultSnap  = Join-Path $StateDir 'owner-registry-snapshot.reg'
if (-not $SnapshotFile) { $SnapshotFile = $DefaultSnap }
$Excluded     = @('Player.log', 'Player-prev.log')
$KeepPrev     = 5

if (@($Backup, $Snapshot, $Compare, $RestoreRegistry).Where({ $_ }).Count -ne 1) {
    Write-Error 'Specify exactly one of -Backup, -Snapshot, -Compare, -RestoreRegistry'
    exit 2
}

function Get-FileHashes {
    $result = [ordered]@{}
    if (-not (Test-Path -LiteralPath $SaveDir)) { return $result }
    $base = (Resolve-Path -LiteralPath $SaveDir).Path.TrimEnd('\')
    Get-ChildItem -LiteralPath $SaveDir -Recurse -File -Force |
        Where-Object { $Excluded -notcontains $_.Name -or $_.DirectoryName -ne $base } |
        Sort-Object FullName |
        ForEach-Object {
            $rel = $_.FullName.Substring($base.Length + 1)
            $result[$rel] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        }
    return $result
}

# Whole key tree: "<subkey>\<value name>" -> "Kind:data" (binary as hex); subkeys as "[key] <subkey>" -> KEY.
# Compares values, not .reg text. Returns $null if the key is missing.
function Get-RegistryValues {
    $root = Get-Item -LiteralPath $RegPsPath -ErrorAction SilentlyContinue
    if (-not $root) { return $null }
    $rootLen = $root.Name.Length
    $result = [ordered]@{}
    $keys = @($root) + @(Get-ChildItem -LiteralPath $RegPsPath -Recurse -ErrorAction SilentlyContinue)
    foreach ($key in ($keys | Sort-Object Name)) {
        $rel = $key.Name.Substring($rootLen).TrimStart('\')
        if ($rel) { $result["[key] $rel"] = 'KEY' }
        foreach ($name in ($key.GetValueNames() | Sort-Object)) {
            $kind = $key.GetValueKind($name)
            $data = $key.GetValue($name, $null, 'DoNotExpandEnvironmentNames')
            $text = switch ($kind) {
                'Binary'      { ($data | ForEach-Object { $_.ToString('x2') }) -join '' }
                'MultiString' { $data -join "`n" }
                default       { [string]$data }
            }
            $label = if ($name) { $name } else { '(default)' }
            if ($rel) { $label = "$rel\$label" }
            $result[$label] = "${kind}:$text"
        }
    }
    return $result
}

function Compare-RegistryValues($old, $new) {
    $list = New-Object System.Collections.Generic.List[string]
    foreach ($k in $old.Keys) {
        if (-not $new.Contains($k))          { $list.Add("REG REMOVED: $k") }
        elseif ($new[$k] -ne $old[$k])       { $list.Add("REG CHANGED: $k  (snapshot $($old[$k]) -> live $($new[$k]))") }
    }
    foreach ($k in $new.Keys) { if (-not $old.Contains($k)) { $list.Add("REG ADDED: $k") } }
    return $list
}

function Export-RegistryKey([string]$Path) {
    & reg.exe export $RegFull $Path /y 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "reg export failed (exit $LASTEXITCODE)" }
}

# Non-empty and carries the key header, otherwise it cannot be a usable snapshot.
function Test-RegFile([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    if ((Get-Item -LiteralPath $Path).Length -eq 0) { return $false }
    return [bool](Select-String -LiteralPath $Path -SimpleMatch "[$RegFull]" -Quiet)
}

function Save-Rotated([string]$Final, [string]$Temp, [string]$Stamp) {
    if (Test-Path -LiteralPath $Final) { Copy-Item -LiteralPath $Final -Destination "$Final.prev-$Stamp" -Force }
    Move-Item -LiteralPath $Temp -Destination $Final -Force
    Get-ChildItem -Path "$Final.prev-*" -File | Sort-Object Name -Descending | Select-Object -Skip $KeepPrev | Remove-Item -Force
}

if ($Backup) {
    if (-not (Test-Path -LiteralPath $SaveDir)) { Write-Error "Save folder not found: $SaveDir"; exit 1 }
    New-Item -ItemType Directory -Force -Path $StateDir | Out-Null
    $dest = Join-Path $StateDir ('owner-save-backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Path $dest | Out-Null
    Copy-Item -Path (Join-Path $SaveDir '*') -Destination $dest -Recurse -Force
    Export-RegistryKey (Join-Path $dest 'registry.reg')
    Write-Host "Backup written to $dest"
    exit 0
}

if ($Snapshot) {
    # 1) gather and verify everything first, 2) write temp files, 3) rotate + rename into place.
    $files  = Get-FileHashes
    $values = Get-RegistryValues
    if ($null -eq $values) { Write-Error "Registry key missing: $RegFull"; exit 1 }
    New-Item -ItemType Directory -Force -Path $StateDir | Out-Null
    $tmpReg = "$DefaultSnap.tmp"; $tmpMan = "$ManifestFile.tmp"; $tmpVal = "$RegSnapJson.tmp"; $tmpInfo = "$InfoFile.tmp"
    try {
        Export-RegistryKey $tmpReg
        if (-not (Test-RegFile $tmpReg)) { throw 'exported .reg is empty or lacks the key header' }
        $files  | ConvertTo-Json | Set-Content -LiteralPath $tmpMan -Encoding UTF8
        $values | ConvertTo-Json | Set-Content -LiteralPath $tmpVal -Encoding UTF8
        [ordered]@{
            time = (Get-Date -Format 'o'); machine = $env:COMPUTERNAME; user = $env:USERNAME
            process = (Get-Process -Id $PID).Path; regKey = $RegFull; valueCount = $values.Count
        } | ConvertTo-Json | Set-Content -LiteralPath $tmpInfo -Encoding UTF8
    } catch {
        Remove-Item -LiteralPath $tmpReg, $tmpMan, $tmpVal, $tmpInfo -Force -ErrorAction SilentlyContinue
        Write-Error "Snapshot failed, previous snapshot left untouched: $_"; exit 1
    }
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    Save-Rotated $DefaultSnap   $tmpReg  $stamp
    Save-Rotated $ManifestFile  $tmpMan  $stamp
    Save-Rotated $RegSnapJson   $tmpVal  $stamp
    Save-Rotated $InfoFile      $tmpInfo $stamp
    Write-Host "Snapshot: $($files.Count) files, $($values.Count) registry entries (values + subkeys)"
    exit 0
}

if ($Compare) {
    foreach ($f in $ManifestFile, $RegSnapJson) {
        if (-not (Test-Path -LiteralPath $f)) { Write-Error "Snapshot missing ($f). Run -Snapshot first."; exit 1 }
    }
    $changes = New-Object System.Collections.Generic.List[string]

    $old = Get-Content -LiteralPath $ManifestFile -Raw | ConvertFrom-Json -AsHashtable
    $new = Get-FileHashes
    foreach ($k in $old.Keys) {
        if (-not $new.Contains($k))       { $changes.Add("FILE REMOVED: $k") }
        elseif ($new[$k] -ne $old[$k])    { $changes.Add("FILE CHANGED: $k") }
    }
    foreach ($k in $new.Keys) { if (-not $old.ContainsKey($k)) { $changes.Add("FILE ADDED: $k") } }

    $oldReg = Get-Content -LiteralPath $RegSnapJson -Raw | ConvertFrom-Json -AsHashtable
    $newReg = Get-RegistryValues
    if ($null -eq $newReg) { $changes.Add("REGISTRY KEY MISSING: $RegFull") }
    else { foreach ($c in (Compare-RegistryValues $oldReg $newReg)) { $changes.Add($c) } }

    if ($changes.Count -eq 0) { Write-Host 'OWNER SAVE UNCHANGED'; exit 0 }
    $changes | ForEach-Object { Write-Host $_ }
    Write-Host 'OWNER SAVE CHANGED'
    exit 1
}

if ($RestoreRegistry) {
    # Validate before touching anything.
    if (-not (Test-RegFile $SnapshotFile)) {
        Write-Error "Snapshot .reg missing, empty or without header [$RegFull]: $SnapshotFile. Nothing deleted."
        exit 1
    }
    $isOwnerDefault = ($RegKey -ieq $DefaultRegKey) -and
        ([IO.Path]::GetFullPath($SnapshotFile) -ieq [IO.Path]::GetFullPath((Join-Path $DefaultStateDir 'owner-registry-snapshot.reg')))
    if (Test-Path -LiteralPath $InfoFile) {
        Write-Host "Snapshot info ($InfoFile):"
        Get-Content -LiteralPath $InfoFile | ForEach-Object { Write-Host "  $_" }
    }
    if ($isOwnerDefault -and -not $Force) {
        Write-Host "Refusing: restoring the owner's key from the owner snapshot requires -Force. Differences (snapshot vs live):"
        if (Test-Path -LiteralPath $RegSnapJson) {
            $live = Get-RegistryValues
            $diff = if ($null -eq $live) { @('REGISTRY KEY MISSING') } else { Compare-RegistryValues (Get-Content -LiteralPath $RegSnapJson -Raw | ConvertFrom-Json -AsHashtable) $live }
            if (@($diff).Count -eq 0) { Write-Host '  (no differences)' } else { $diff | ForEach-Object { Write-Host "  $_" } }
        } else { Write-Host '  (no values snapshot to diff against)' }
        exit 1
    }

    $keyExists = Test-Path -LiteralPath $RegPsPath
    $prerestore = $null
    if ($keyExists) {
        New-Item -ItemType Directory -Force -Path $StateDir | Out-Null
        $prerestore = Join-Path $StateDir ('registry-prerestore-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.reg')
        Export-RegistryKey $prerestore
        if (-not (Test-RegFile $prerestore)) { Write-Error "Pre-restore export is invalid ($prerestore). Nothing deleted."; exit 1 }
        Write-Host "Pre-restore export: $prerestore"
        & reg.exe delete $RegFull /f 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { Write-Error "reg delete failed (exit $LASTEXITCODE)"; exit 1 }
    }
    & reg.exe import $SnapshotFile 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Host "reg import of the snapshot FAILED (exit $LASTEXITCODE)."
        if ($prerestore) {
            & reg.exe import $prerestore 2>&1 | Out-Null
            if ($LASTEXITCODE -eq 0) { Write-Host "Re-imported the pre-restore export $prerestore; key is back as it was." }
            else { Write-Host "Re-import of $prerestore ALSO FAILED. Restore it by hand: reg import `"$prerestore`"" }
        }
        exit 1
    }
    Write-Host 'Registry restored from snapshot'
    exit 0
}
