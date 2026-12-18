<#
.SYNOPSIS
  Make dist\game-files.json: the signed list of the game's original files and their SHA-256, for the launcher to check a
  player's game folder against. The game itself is not published, only this list. Nothing leaves this PC unless -Publish.
  Usage: pwsh tools\make-game-manifest.ps1 -GameFiles "C:\Games\PvZ42\Game Files" [-Publish]
  Second versions: -FromList dist\game-files.json -AlsoZip <the author's game zip> keeps the list as it is and signs the zip's
  differing files as accepted second versions (the author re-uploaded 4.2 on 2026-12-14).
#>
[CmdletBinding()]
param([string]$GameFiles, [string]$FromList, [string]$AlsoZip, [switch]$Publish, [string]$Repo = 'TrickerNoxics14/pvz-fusion-coop')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$keyFile = Join-Path $env:USERPROFILE '.fusionmp\update-key.pem'
if (-not (Test-Path -LiteralPath $keyFile)) { throw "the signing key $keyFile is missing" }
& dotnet build (Join-Path $root 'src\FusionMP.Core') -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'build failed' }
$dll = Get-ChildItem (Join-Path $root 'src\FusionMP.Core\bin\Release') -Recurse -Filter FusionMP.Core.dll | Select-Object -First 1
Add-Type -Path $dll.FullName
$rsa = [System.Security.Cryptography.RSA]::Create(); $rsa.ImportFromPem((Get-Content -LiteralPath $keyFile -Raw))
# The key must be the one built into the launcher, or no launcher would accept the list.
$public = [string]::new([System.Security.Cryptography.PemEncoding]::Write('PUBLIC KEY', $rsa.ExportSubjectPublicKeyInfo())) -replace "`r", ''
if (-not ((Get-Content -LiteralPath (Join-Path $root 'src\FusionMP.Updater\PublicKey.cs') -Raw) -replace "`r", '').Contains($public)) { throw 'the signing key is not the one built into the launcher' }
if ($FromList) {
    $list = [FusionMP.Core.Update.GameManifest]::Read([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $FromList).Path), $public)
    if ($list -eq $null) { throw "$FromList does not verify" }
    $files = New-Object 'System.Collections.Generic.SortedDictionary[string,string]' ([StringComparer]::Ordinal)
    foreach ($k in $list.Files.Keys) { $files[$k] = $list.Files[$k] }
    $also = New-Object 'System.Collections.Generic.SortedDictionary[string,string]' ([StringComparer]::Ordinal)
    foreach ($k in $list.Also.Keys) { $also[$k] = $list.Also[$k] }
    if ($AlsoZip) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $AlsoZip).Path)
        try {
            $sha = [Security.Cryptography.SHA256]::Create()
            foreach ($e in $zip.Entries) {
                $rel = $e.FullName.Replace('\', '/'); if ($rel.EndsWith('/') -or -not $files.ContainsKey($rel)) { continue }
                $st = $e.Open(); try { $h = [Convert]::ToHexString($sha.ComputeHash($st)) } finally { $st.Dispose() }
                if ($h -ne $files[$rel]) { $also[$rel] = $h; Write-Host "second version: $rel" }
            }
        } finally { $zip.Dispose() }
    }
    $bytes = [FusionMP.Core.Update.GameManifest]::Sign($files, $rsa, $also)
} elseif ($GameFiles) {
    $bytes = [FusionMP.Core.Update.GameManifest]::Make((Resolve-Path -LiteralPath $GameFiles).Path, $rsa)
} else { throw 'give -GameFiles, or -FromList (with -AlsoZip)' }
$out = Join-Path $root 'dist'; New-Item -ItemType Directory -Force -Path $out | Out-Null
$file = Join-Path $out 'game-files.json'
[IO.File]::WriteAllBytes($file, $bytes)
$m = [FusionMP.Core.Update.GameManifest]::Read($bytes, $public)
if ($m -eq $null) { throw 'the list just made does not verify' }
Write-Host "game-files.json: $($m.Files.Count) files, $($m.Also.Count) second versions, signed, $([int]($bytes.Length/1024)) KB"
if ($Publish) { gh release upload fusion-4.2 $file --repo $Repo --clobber; if ($LASTEXITCODE -ne 0) { throw 'publishing failed' } }
