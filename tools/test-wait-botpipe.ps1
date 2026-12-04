<#
.SYNOPSIS
  Dry test for launch.ps1's Wait-BotPipe against a fake pipe server (FusionMP-P9): a server that never replies must make
  it fail at its deadline instead of hanging; a reply with save isolation applied succeeds; a reply without it (or with
  owner-folder alarms) fails at once. No game is started.
#>
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'launch.ps1'
$ast = [System.Management.Automation.Language.Parser]::ParseFile($src, [ref]$null, [ref]$null)
$fn = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Wait-BotPipe' }, $true)
if (-not $fn) { throw 'Wait-BotPipe not found' }
Invoke-Expression $fn.Extent.Text

# $reply = the line to answer with; empty = accept and stay silent.
function Start-FakeServer([string]$reply) {
    Start-Job -ArgumentList $reply -ScriptBlock {
        param($reply)
        $s = New-Object System.IO.Pipes.NamedPipeServerStream('FusionMP-P9', [System.IO.Pipes.PipeDirection]::InOut, 1)
        $s.WaitForConnection()
        $r = New-Object System.IO.StreamReader($s); $null = $r.ReadLine()
        if ($reply) { $w = New-Object System.IO.StreamWriter($s); $w.AutoFlush = $true; $w.WriteLine($reply); Start-Sleep -Seconds 2 }
        else { Start-Sleep -Seconds 60 }
        $s.Dispose()
    }
}
function Reply([string]$data) { '{"id":1,"ok":true,"data":' + $data + ',"error":null}' }
$proc = Get-Process -Id $PID   # stands in for a still-running game process
$fail = 0

$job = Start-FakeServer ''
$sw = [Diagnostics.Stopwatch]::StartNew()
try { Wait-BotPipe 'P9' $proc 4; Write-Host 'FAIL: silent server was accepted'; $fail++ }
catch { Write-Host ("silent server -> '{0}' after {1:n1}s" -f $_.Exception.Message, $sw.Elapsed.TotalSeconds); if ($sw.Elapsed.TotalSeconds -gt 12) { Write-Host 'FAIL: took too long'; $fail++ } }
Stop-Job $job; Remove-Job $job -Force

$job = Start-FakeServer (Reply '{"isolation":{"applied":true,"dataPath":"x","alarms":0}}')
try { Wait-BotPipe 'P9' $proc 15; Write-Host 'isolated reply -> OK' }
catch { Write-Host "FAIL: isolated reply rejected: $($_.Exception.Message)"; $fail++ }
Stop-Job $job; Remove-Job $job -Force

foreach ($case in @(
        @('not applied', '{"isolation":{"applied":false,"dataPath":"C:\\Users\\owner","alarms":0}}'),
        @('alarm', '{"isolation":{"applied":true,"dataPath":"x","alarms":1}}'),
        @('no isolation field', '{}'))) {
    $job = Start-FakeServer (Reply $case[1])
    try { Wait-BotPipe 'P9' $proc 15; Write-Host "FAIL: $($case[0]) was accepted"; $fail++ }
    catch {
        if ($_.Exception.Message -match 'NOT isolated') { Write-Host "$($case[0]) -> '$($_.Exception.Message)'" }
        else { Write-Host "FAIL: $($case[0]) failed for another reason: $($_.Exception.Message)"; $fail++ }
    }
    Stop-Job $job; Remove-Job $job -Force
}

if ($fail) { Write-Host "$fail FAILED"; exit 1 } else { Write-Host 'ALL OK' }
