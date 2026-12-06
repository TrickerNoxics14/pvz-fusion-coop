<#
.SYNOPSIS
  Make dist\game-files.json: the signed list of the game's original files and their SHA-256, for the launcher to check a
  player's game folder against. The game itself is not published, only this list. Nothing leaves this PC unless -Publish.
  Usage: pwsh tools\make-game-manifest.ps1 -GameFiles "C:\Games\PvZ42\Game Files" [-Publish]
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$GameFiles, [switch]$Publish, [string]$Repo = 'TrickerNoxics14/pvz-fusion-coop')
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
$bytes = [FusionMP.Core.Update.GameManifest]::Make((Resolve-Path -LiteralPath $GameFiles).Path, $rsa)
$out = Join-Path $root 'dist'; New-Item -ItemType Directory -Force -Path $out | Out-Null
$file = Join-Path $out 'game-files.json'
[IO.File]::WriteAllBytes($file, $bytes)
$m = [FusionMP.Core.Update.GameManifest]::Read($bytes, $public)
if ($m -eq $null) { throw 'the list just made does not verify' }
Write-Host "game-files.json: $($m.Files.Count) files, signed, $([int]($bytes.Length/1024)) KB"
if ($Publish) { gh release upload fusion-4.2 $file --repo $Repo --clobber; if ($LASTEXITCODE -ne 0) { throw 'publishing failed' } }
