<#
.SYNOPSIS
  Make a signed update from the current code: dist\update\FusionMP.dll and update.json.
  Nothing leaves this PC unless -Publish is given (it creates a GitHub release in the public updates repo).
  The signing key is made on first use and stays in %USERPROFILE%\.fusionmp; its public half is written into the updater.
#>
[CmdletBinding()]
param([switch]$NewKey, [switch]$Publish, [string]$Repo = 'TrickerNoxics14/pvz-fusion-coop', [switch]$KeyOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
# First, before this script rewrites the public key file (it would always look uncommitted after that).
if ($Publish -and (git -C $root status --porcelain -- src)) { throw 'uncommitted or new files under src; commit first' }
$keyDir = Join-Path $env:USERPROFILE '.fusionmp'
$keyFile = Join-Path $keyDir 'update-key.pem'
$rsa = [System.Security.Cryptography.RSA]::Create(3072)
$publicFile = Join-Path $root 'src\FusionMP.Updater\PublicKey.cs'
# Friends' updaters accept only the key built into them: never swap it by accident.
if (-not $NewKey -and (Test-Path -LiteralPath $publicFile) -and -not (Test-Path -LiteralPath $keyFile)) { throw "the signing key $keyFile is missing. Restore your copy; -NewKey makes another, and every friend must then reinstall the updater." }
if ((Test-Path -LiteralPath $keyFile) -and -not $NewKey) { $rsa.ImportFromPem((Get-Content -LiteralPath $keyFile -Raw)) }
else {
    New-Item -ItemType Directory -Force -Path $keyDir | Out-Null
    $pem = [string]::new([System.Security.Cryptography.PemEncoding]::Write('PRIVATE KEY', $rsa.ExportPkcs8PrivateKey()))
    Set-Content -LiteralPath $keyFile -Value $pem
    Write-Host "made a new signing key: $keyFile (keep a copy; without it no more updates can be signed)"
}
$public = [string]::new([System.Security.Cryptography.PemEncoding]::Write('PUBLIC KEY', $rsa.ExportSubjectPublicKeyInfo())) -replace "`r", ''
$cs = "namespace FusionMP.Updater`n{`n    /// <summary>The public half of the owner's signing key (written by tools/release-update.ps1).</summary>`n    static class PublicKey`n    {`n        public const string Pem = @`"$public`";`n    }`n}`n"
if (-not $NewKey -and (Test-Path -LiteralPath $publicFile) -and ((Get-Content -LiteralPath $publicFile -Raw) -replace "`r", '') -ne $cs) { throw 'the signing key does not match the one built into the updater; -NewKey if that is intended' }
# Only when the key changed: rewriting an equal file (line endings) made every release build say "-dirty" (2026-12-08).
if ($NewKey -or -not (Test-Path -LiteralPath $publicFile) -or ((Get-Content -LiteralPath $publicFile -Raw) -replace "`r", '') -ne $cs) { Set-Content -LiteralPath $publicFile -Value $cs -NoNewline }
if ($KeyOnly) { exit 0 }

& dotnet build (Join-Path $root 'src\FusionMP') -c Release --nologo -v quiet -p:GameDir='C:\Games\PvZF42\P1'
if ($LASTEXITCODE -ne 0) { throw 'build failed' }
$out = Join-Path $root 'dist\update'
New-Item -ItemType Directory -Force -Path $out | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'src\FusionMP\bin\Release\net6.0\FusionMP.dll') -Destination $out -Force
$v = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $out 'FusionMP.dll'))
$build = ($v.FileMinorPart -shl 16) -bor $v.FileBuildPart
$sha = (Get-FileHash -LiteralPath (Join-Path $out 'FusionMP.dll') -Algorithm SHA256).Hash
$signed = [System.Text.Encoding]::UTF8.GetBytes("FusionMP`n$build`n$sha")
$sig = [Convert]::ToBase64String($rsa.SignData($signed, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1))
[ordered]@{ build = $build; sha256 = $sha; signature = $sig } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $out 'update.json')
Write-Host "update build $build ready in $out"
if ($Publish) {
    # 4.2 has its own fixed release, never "latest": 4.0.5.2 players' updaters read the latest one.
    $files = (Join-Path $out 'FusionMP.dll'), (Join-Path $out 'update.json')
    gh release view fusion-4.2 --repo $Repo *> $null
    if ($LASTEXITCODE -eq 0) { gh release edit fusion-4.2 --repo $Repo --prerelease; gh release upload fusion-4.2 @files --repo $Repo --clobber }
    else { gh release create fusion-4.2 @files --repo $Repo --title 'FusionMP for Fusion 4.2' --notes 'Updates for the Fusion 4.2 co-op mod.' --prerelease }   # a prerelease is never "latest"
    if ($LASTEXITCODE -ne 0) { throw 'publishing failed' }
}
