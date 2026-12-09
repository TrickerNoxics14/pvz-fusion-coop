<#
.SYNOPSIS
  Make a signed Floating Pot release: dist\addon\FloatingPot.dll and floatpot.json (build, SHA-256, the owner's signature).
  The launcher installs only this signed file. Nothing leaves this PC unless -Publish.
#>
[CmdletBinding()]
param([switch]$Publish, [string]$Repo = 'TrickerNoxics14/pvz-fusion-coop', [string]$GameDir = 'C:\Games\PvZF42\P1')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$keyFile = Join-Path $env:USERPROFILE '.fusionmp\update-key.pem'
if (-not (Test-Path -LiteralPath $keyFile)) { throw "the signing key $keyFile is missing" }
$rsa = [System.Security.Cryptography.RSA]::Create(); $rsa.ImportFromPem((Get-Content -LiteralPath $keyFile -Raw))
$public = [string]::new([System.Security.Cryptography.PemEncoding]::Write('PUBLIC KEY', $rsa.ExportSubjectPublicKeyInfo())) -replace "`r", ''
if (-not ((Get-Content -LiteralPath (Join-Path $root 'src\FusionMP.Updater\PublicKey.cs') -Raw) -replace "`r", '').Contains($public)) { throw 'the signing key is not the one built into the launcher' }
if ($Publish -and (git -C $root status --porcelain -- src)) { throw 'uncommitted or new files under src; commit first' }
& dotnet build (Join-Path $root 'src\FloatingPot') -c Release --nologo -v quiet "-p:GameDir=$GameDir"
if ($LASTEXITCODE -ne 0) { throw 'build failed' }
$out = Join-Path $root 'dist\addon'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$dll = Join-Path $out 'FloatingPot.dll'
Copy-Item -LiteralPath (Join-Path $root 'src\FloatingPot\bin\Release\net6.0\FloatingPot.dll') -Destination $dll -Force
$v = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($dll)
$build = ($v.FileMinorPart -shl 16) -bor $v.FileBuildPart
$sha = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
$signed = [System.Text.Encoding]::UTF8.GetBytes("FusionMP-AddOn`nFloatingPot.dll`n$build`n$sha")
$sig = [Convert]::ToBase64String($rsa.SignData($signed, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1))
$json = Join-Path $out 'floatpot.json'
[ordered]@{ build = $build; sha256 = $sha; signature = $sig } | ConvertTo-Json | Set-Content -LiteralPath $json
Write-Host "Floating Pot build $build signed: $out"
if ($Publish) {
    gh release upload fusion-4.2 $dll $json --repo $Repo --clobber
    if ($LASTEXITCODE -ne 0) { throw 'publishing failed' }
}
