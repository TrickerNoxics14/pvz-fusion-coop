<#
.SYNOPSIS
  Make a signed launcher update: dist\launcher\FusionMP-Launcher-4.2.exe and launcher.json (build number, SHA-256, the owner's
  signature). Players' launchers fetch both from the update release and replace themselves. Nothing leaves this PC unless -Publish.
  Raise `Build` in src\FusionMP.Core\Update\LauncherUpdate.cs first: a launcher only updates to a HIGHER build.
#>
[CmdletBinding()]
param([switch]$Publish, [string]$Repo = 'TrickerNoxics14/pvz-fusion-coop', [string]$OutDir)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$keyFile = Join-Path $env:USERPROFILE '.fusionmp\update-key.pem'
if (-not (Test-Path -LiteralPath $keyFile)) { throw "the signing key $keyFile is missing" }
$src = Get-Content -LiteralPath (Join-Path $root 'src\FusionMP.Core\Update\LauncherUpdate.cs') -Raw
if ($src -notmatch 'public const int Build = (\d+);') { throw 'cannot read Build from LauncherUpdate.cs' }
$build = [int]$Matches[1]
$rsa = [System.Security.Cryptography.RSA]::Create(); $rsa.ImportFromPem((Get-Content -LiteralPath $keyFile -Raw))
# The key must be the one built into the launcher, or no launcher would accept the update.
$public = [string]::new([System.Security.Cryptography.PemEncoding]::Write('PUBLIC KEY', $rsa.ExportSubjectPublicKeyInfo())) -replace "`r", ''
if (-not ((Get-Content -LiteralPath (Join-Path $root 'src\FusionMP.Updater\PublicKey.cs') -Raw) -replace "`r", '').Contains($public)) { throw 'the signing key is not the one built into the launcher' }
if ($Publish -and (git -C $root status --porcelain -- src)) { throw 'uncommitted or new files under src; commit first' }
& dotnet build (Join-Path $root 'src\FusionMP.Updater') -c Release --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'updater build failed' }
$pub = Join-Path ([IO.Path]::GetTempPath()) ('launcher-pub-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
# Framework-dependent single file: the plain build is an exe that needs a dll beside it and cannot update anyone.
& dotnet publish (Join-Path $root 'src\FusionMP.Launcher') -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none --nologo -v quiet -o $pub
if ($LASTEXITCODE -ne 0) { throw 'launcher publish failed' }
$out = if ($OutDir) { $OutDir } else { Join-Path $root 'dist\launcher' }
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe = Join-Path $out 'FusionMP-Launcher-4.2.exe'
Copy-Item (Join-Path $pub 'FusionMP-Launcher-4.2.exe') $exe -Force
Remove-Item $pub -Recurse -Force
$sha = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
$signed = [System.Text.Encoding]::UTF8.GetBytes("FusionMP-Launcher`n$build`n$sha")
$sig = [Convert]::ToBase64String($rsa.SignData($signed, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1))
$json = Join-Path $out 'launcher.json'
[ordered]@{ build = $build; sha256 = $sha; signature = $sig } | ConvertTo-Json | Set-Content -LiteralPath $json
Write-Host "launcher build $build, $([int]((Get-Item $exe).Length / 1KB)) KB, signed: $out"
if ($Publish) {
    gh release upload fusion-4.2 $exe $json --repo $Repo --clobber
    if ($LASTEXITCODE -ne 0) { throw 'publishing failed' }
    gh release upload launcher-4.2 $exe --repo $Repo --clobber
    Write-Host 'published to the fusion-4.2 release (players update on their next start)'
}
