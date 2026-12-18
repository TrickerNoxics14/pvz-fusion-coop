<#
.SYNOPSIS
  Dry test for launch.ps1: the two gates with fake process lists, the wait for free commit with fake readings and a
  fake clock, the pid file and process selection, the copy
  preflight and snapshot check on scratch folders, stopping a started "copy" (a throwaway sleeping pwsh), and real
  `launch.ps1 -DryRun` runs that must print the verdicts and start nothing. No game is started; -Kill is never run.
#>
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'launch.ps1'
$parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($src, [ref]$null, [ref]$parseErrors)
if ($parseErrors) { throw "launch.ps1 does not parse: $($parseErrors[0].Message)" }
foreach ($name in 'Get-BigOthers', 'Get-ForeignGames', 'Get-GateResult', 'Read-Pids', 'Get-TrackedProcess',
                  'Get-CopyProcesses', 'Get-CopyProblems', 'Test-Snapshot', 'Stop-StartedCopy', 'Wait-Gate') {
    $fn = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name }, $true)
    if (-not $fn) { throw "$name not found" }
    Invoke-Expression $fn.Extent.Text
}
$fail = 0
function Check($ok, $what) { if ($ok) { Write-Host "ok   $what" } else { Write-Host "FAIL $what"; $script:fail++ } }
function P($n, $id, $mb) { [pscustomobject]@{ ProcessName = $n; Id = $id; WorkingSet64 = [long]$mb * 1MB } }

$procs = @((P 'PlantsVsZombiesRH' 1 3000), (P 'chrome' 2 1500), (P 'notepad' 3 50), (P 'blender' 4 2500))
$others = Get-BigOthers $procs 'PlantsVsZombiesRH' 1GB
Check ($others.Count -eq 2) 'game and small processes are not counted as others'
Check ($others[0].ProcessName -eq 'blender') 'others sorted biggest first'

$r = Get-GateResult 20 13 $others $false
Check (-not $r.Ok -and $r.Reasons.Count -eq 1 -and $r.Reasons[0] -match 'blender' -and $r.Reasons[0] -match 'chrome') 'big others refuse and name the processes'
$sys = Get-BigOthers @((P 'PlantsVsZombiesRH' 1 3000), (P 'Memory Compression' 5 1600), (P 'dwm' 6 1200)) 'PlantsVsZombiesRH' 1GB
Check ($sys.Count -eq 0) 'Memory Compression at 1600 MB yields no big-others'
$r = Get-GateResult 20 13 $others $true
Check ($r.Ok) '-AllowOthers lets big others through'
$r = Get-GateResult 12.9 13 @() $false
Check (-not $r.Ok -and $r.Reasons[0] -match '13') 'free commit below 13 GB refuses'
$r = Get-GateResult 20 13 $null $false
Check ($r.Ok -and $r.Reasons.Count -eq 0) 'null others list (nothing big running) passes'
$r = Get-GateResult 20 13 @() $false
Check ($r.Ok) 'empty others list passes'
$e = Get-BigOthers @() 'PlantsVsZombiesRH' 1GB
$r = Get-GateResult 20 13 $e $false
Check ($r.Ok) 'result of Get-BigOthers on an empty list passes'
$r = Get-GateResult 13 13 @() $false
Check ($r.Ok) 'exactly 13 GB passes'
$r = Get-GateResult 5 13 $others $true
Check (-not $r.Ok) '-AllowOthers does not waive the commit gate'
$r = Get-GateResult 5 13 $others $false
Check ($r.Reasons.Count -eq 2) 'both reasons reported'

# ---- waiting for free commit to settle (memory readings, clock and sleep are fakes: nothing really waits) ----
# $readings: free GB seen by each successive check; the last one repeats. $later: a problem that appears after the first check.
function Invoke-FakeWait([double[]]$readings, [int]$started = 3, $big = @(), $foreign = @(), $problems = @(), $later = @()) {
    $script:clock = [datetime]'2026-01-01'; $script:slept = 0; $script:reads = 0; $script:quiet = @()
    $check = {
        param($q)
        $free = $readings[[math]::Min($script:reads, $readings.Count - 1)]
        $found = @($problems) + $(if ($script:reads -gt 0) { @($later) })
        $script:reads++; $script:quiet += $q
        Get-GateResult $free 13 $big $false $foreign $found
    }
    $all = @(Wait-Gate $check $started 90 { $script:clock } { param($s) $script:clock = $script:clock.AddSeconds($s); $script:slept += $s } 6>&1)
    $script:lines = @($all | Where-Object { $_ -is [System.Management.Automation.InformationRecord] } | ForEach-Object { "$_" })
    $all | Where-Object { $_ -isnot [System.Management.Automation.InformationRecord] }
}
$r = Invoke-FakeWait 10.82, 11.9, 13.4
Check ($r.Ok -and $slept -eq 10 -and $reads -eq 3) 'passes as soon as free commit settles'
Check (($quiet -join ',') -eq 'False,True,True') 'only the first check prints the resource list'
Check ($lines.Count -eq 2 -and $lines[0] -match 'Waiting up to 90 s.*10\.82 GB' -and $lines[1] -match 'Waited 10 s.*13\.4 GB') 'one line when the wait starts, one with the final reading'
$r = Invoke-FakeWait 10.82
Check (-not $r.Ok -and $slept -eq 90 -and $reads -eq 19 -and $r.Reasons[0] -match 'need >= 13') 'refuses after the time limit, checking every 5 s, threshold unchanged'
Check ($lines.Count -eq 2 -and $lines[1] -match 'Waited 90 s.*10\.82 GB') 'the final reading is printed when it refuses'
$r = Invoke-FakeWait 12.99, 13
Check ($r.Ok -and $slept -eq 5) 'exactly 13 GB ends the wait'
$r = Invoke-FakeWait 20
Check ($r.Ok -and $slept -eq 0 -and $lines.Count -eq 0) 'no wait and no wait lines when the gates pass'
$r = Invoke-FakeWait 10.82 -big $others
Check (-not $r.Ok -and $slept -eq 0 -and $reads -eq 1 -and $r.Reasons.Count -eq 2) 'no wait when other big programs also refuse'
$r = Invoke-FakeWait 10.82 -foreign @([pscustomobject]@{ Id = 12; Path = 'D:\MyGame\PlantsVsZombiesRH.exe' })
Check (-not $r.Ok -and $slept -eq 0) "no wait when the owner's own game also refuses"
$r = Invoke-FakeWait 10.82 -problems 'P4: missing version.dll'
Check (-not $r.Ok -and $slept -eq 0 -and $r.Reasons.Count -eq 2) 'no wait when a copy or state problem also refuses'
$r = Invoke-FakeWait 20 -problems 'P4: missing version.dll'
Check (-not $r.Ok -and $slept -eq 0) 'a copy or state problem alone refuses at once'
$r = Invoke-FakeWait 10.82, 20 -later 'registry-dirty.flag is gone'
Check (-not $r.Ok -and $slept -eq 5 -and $r.Reasons[0] -match 'dirty') 'every gate is evaluated again after the wait'
$r = Invoke-FakeWait 10.82, 20 -started 0
Check (-not $r.Ok -and $slept -eq 0 -and $reads -eq 1) 'no wait before the first copy'
$calls = @($ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Wait-Gate' }, $true))
$inLoop = $calls.Count -eq 1 -and $calls[0].Extent.Text -match '\$started \$SettleSeconds$'
Check ($inLoop -and $ast.Extent.Text -match 'if \(\$started -gt 0\) \{\s+\$g = Wait-Gate') 'the launch loop waits only after it has started a copy'

$out = & pwsh -NoProfile -File $src -DryRun -AllowOthers:$false -Root (Join-Path $env:TEMP 'fmp-gate-test') 2>&1 | Out-String
function G($id, $path) { [pscustomobject]@{ ProcessName = 'PlantsVsZombiesRH'; Id = $id; WorkingSet64 = 100MB; Path = $path } }
$root = 'C:\Games\PvZF_MP'
$games = @((G 10 'C:\Games\PvZF_MP\P1\PlantsVsZombiesRH.exe'), (G 11 'c:\games\pvzf_mp\P2\PlantsVsZombiesRH.exe'),
    (G 12 'D:\MyGame\PlantsVsZombiesRH.exe'), (G 13 'C:\Games\PvZF_MP_other\PlantsVsZombiesRH.exe'), (G 14 $null))
$f = Get-ForeignGames $games 'PlantsVsZombiesRH' $root
Check (($f.Id -join ',') -eq '12,13,14') 'only games outside the test root (or with no readable path) are foreign'
Check (@(Get-ForeignGames @((P 'chrome' 2 1500)) 'PlantsVsZombiesRH' $root).Count -eq 0) 'other programs are not foreign games'
$r = Get-GateResult 20 13 @() $false $f
Check (-not $r.Ok -and $r.Reasons[0] -match 'pid 12') "the owner's own game refuses"
$r = Get-GateResult 20 13 @() $true $f
Check (-not $r.Ok) '-AllowOthers does not waive a foreign game'
$r = Get-GateResult 20 13 @() $false (Get-ForeignGames @($games[0], $games[1]) 'PlantsVsZombiesRH' $root)
Check ($r.Ok) 'test copies under the root do not refuse'

# Compute the verdict the same way launch.ps1 does for the current machine state and require -DryRun to print exactly that.
$os = Get-CimInstance Win32_OperatingSystem
$freeGB = [math]::Round($os.FreeVirtualMemory / 1MB, 2)
$big = Get-BigOthers @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.WorkingSet64 -gt 1GB }) 'PlantsVsZombiesRH' 1GB
$own = Get-ForeignGames @(Get-Process -Name 'PlantsVsZombiesRH' -ErrorAction SilentlyContinue) 'PlantsVsZombiesRH' (Join-Path $env:TEMP 'fmp-gate-test')
$exp = Get-GateResult $freeGB 13 $big $false $own
Write-Host ("machine: free {0} GB, big others {1} -> expected {2}" -f $freeGB, @($big).Count, $(if ($exp.Ok) { 'PASS' } else { 'FAIL' }))
if ($exp.Ok) { Check ($out -match 'Gates: PASS') '-DryRun prints Gates: PASS (machine is clear)' }
else {
    Check ($out -match 'Gates: FAIL') '-DryRun prints Gates: FAIL (machine is not clear)'
    Check (($out -split "`n" | Where-Object { $_ -match 'Gates: FAIL' }).Count -eq $exp.Reasons.Count) '-DryRun prints one FAIL line per expected reason'
}
Check ($out -match 'DryRun') 'launch.ps1 -DryRun ran'
Check ($out -notmatch 'Registry snapshot') 'DryRun launches nothing and snapshots nothing'

# ---- the pid file and the tracked processes ----
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('fmp-launch-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    $PidFile = Join-Path $tmp 'pids.json'
    function Read-Case($text) { [System.IO.File]::WriteAllText($PidFile, $text); @(Read-Pids 6>$null) }
    Check (@(Read-Case '[{"copy":"P1","pid":12,"start":5}]').Count -eq 1) 'a good pids.json is read'
    Check (@(Read-Case '[]').Count -eq 0) 'an empty list is read'
    Check (@(Read-Case '[{"copy":"P1","pid":12,').Count -eq 0) 'a truncated pids.json does not throw'
    Check (@(Get-ChildItem "$PidFile.damaged-*").Count -ge 1) 'the damaged file is kept aside'
    Check (@(Read-Case ([string]::new([char]0, 40))).Count -eq 0) 'a NUL-filled pids.json does not throw'
    $mixed = @(Read-Case '[null,{"copy":"P2","pid":"x","start":1},{"copy":"P3","pid":33,"start":7}]')
    Check ($mixed.Count -eq 1 -and $mixed[0].pid -eq 33) 'damaged entries are skipped, good ones kept'

    $threw = $false; $r4 = $null
    try { $r4 = Get-TrackedProcess ([pscustomobject]@{ pid = 4; start = 1 }) } catch { $threw = $true }
    Check (-not $threw -and $null -eq $r4) 'a reused pid the user cannot inspect (pid 4) is not ours and does not abort'
    $me = Get-Process -Id $PID
    Check ($null -eq (Get-TrackedProcess ([pscustomobject]@{ pid = $PID; start = 1 }))) 'a pid with another start time is not ours'
    Check ((Get-TrackedProcess ([pscustomobject]@{ pid = $PID; start = $me.StartTime.ToFileTimeUtc() })).Id -eq $PID) 'pid and start time match'
    Check ($null -eq (Get-TrackedProcess ([pscustomobject]@{ pid = 999999; start = 1 }))) 'a pid that is gone'

    # ---- which processes -Kill may stop without a record ----
    $found = Get-CopyProcesses @((G 1 'C:\Games\PvZF_MP\P1\PlantsVsZombiesRH.exe'), (G 2 'c:\games\pvzf_mp\p4\PlantsVsZombiesRH.exe'),
        (G 3 'C:\Games\PvZF_MP\_base\PlantsVsZombiesRH.exe'), (G 4 'C:\Games\PvZF_MP\P7\PlantsVsZombiesRH.exe'),
        (G 5 'C:\Games\PvZFusion_CoopTest\PlantsVsZombiesRH.exe'), (G 6 'C:\Games\PvZF_MP_other\P1\PlantsVsZombiesRH.exe'),
        (G 7 $null), (G 8 'C:\Games\PvZF_MP\P1\..\..\Own\PlantsVsZombiesRH.exe')) 'PlantsVsZombiesRH' 'C:\Games\PvZF_MP'
    Check (($found.Id -join ',') -eq '1,2') 'only games inside <root>\P1..P6 are ours to stop'
    Check (@(Get-CopyProcesses @((G 1 'C:\Games\PvZF_MP\P1\x.exe')) 'PlantsVsZombiesRH' 'C:\Games').Count -eq 0) 'a root passed one level too high stops nothing'

    # ---- preflight: a copy starts only when it cannot touch the owner's save ----
    function New-Copy([string]$id) {
        $d = Join-Path $tmp $id
        New-Item -ItemType Directory -Force -Path (Join-Path $d 'Mods'), (Join-Path $d 'UserData\FusionMP') | Out-Null
        foreach ($f in 'PlantsVsZombiesRH.exe', 'version.dll', 'Mods\FusionMP.dll') { Set-Content -LiteralPath (Join-Path $d $f) -Value 'fake' }
        Set-Content -LiteralPath (Join-Path $d 'UserData\FusionMP\testcopy.json') -Value "{""id"":""$id"",""window"":[0,0,960,540],""mute"":false}"
        $d
    }
    function Problems([string]$id, $games = @()) { @(Get-CopyProblems $tmp $id $games 'PlantsVsZombiesRH') }
    $p1 = New-Copy 'P1'
    Check ((Problems 'P1').Count -eq 0) 'a complete copy passes'
    foreach ($f in 'PlantsVsZombiesRH.exe', 'version.dll', 'Mods\FusionMP.dll', 'UserData\FusionMP\testcopy.json') {
        $path = Join-Path $p1 $f
        $keep = Get-Content -LiteralPath $path -Raw
        Remove-Item -LiteralPath $path
        $pr = Problems 'P1'
        Check ($pr.Count -ge 1 -and ($pr -join ' ').Contains("missing $f")) "a copy without $f is refused"
        Set-Content -LiteralPath $path -Value $keep -NoNewline
    }
    $cfg = Join-Path $p1 'UserData\FusionMP\testcopy.json'
    Set-Content -LiteralPath $cfg -Value '{"id":"P2"}'
    Check (((Problems 'P1') -join ' ') -match "id 'P2', expected 'P1'") "another copy's testcopy.json is refused"
    Set-Content -LiteralPath $cfg -Value '{"id":'
    Check ((Problems 'P1').Count -eq 1) 'an unreadable testcopy.json is refused'
    Set-Content -LiteralPath $cfg -Value '{"id":"P1"}'
    foreach ($bad in 'P7', 'P0', 'p1', '..\P1', '_base', 'P1\..\_base') { Check (((Problems $bad) -join ' ') -match 'not a test copy name') "copy name '$bad' is refused" }
    $running = G 42 (Join-Path $p1 'PlantsVsZombiesRH.exe')
    Check (((Problems 'P1' @($running)) -join ' ') -match 'already running \(pid 42\)') 'a copy that is already running is not started again'

    # ---- the registry snapshot that a dirty session relies on ----
    $snap = Join-Path $tmp 'snap.reg'
    $key = 'HKEY_CURRENT_USER\Software\Scratch'
    Check (-not (Test-Snapshot $snap $key)) 'a missing snapshot is invalid'
    Set-Content -LiteralPath $snap -Value '' -NoNewline
    Check (-not (Test-Snapshot $snap $key)) 'an empty snapshot is invalid'
    Set-Content -LiteralPath $snap -Value "Windows Registry Editor Version 5.00`r`n[HKEY_CURRENT_USER\Software\Other]"
    Check (-not (Test-Snapshot $snap $key)) 'a snapshot of another key is invalid'
    Set-Content -LiteralPath $snap -Value "Windows Registry Editor Version 5.00`r`n[$key]" -Encoding Unicode
    Check (Test-Snapshot $snap $key) 'a snapshot holding the key is valid'

    # ---- stopping the copy that was just started (a sleeping pwsh stands in for the game) ----
    $fake = Start-Process -FilePath (Get-Process -Id $PID).Path -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command', 'Start-Sleep 120'
    $stopped = Stop-StartedCopy 'P1' $fake 6>$null
    Check ($stopped -eq $true -and $fake.HasExited) 'the started process is stopped'
    Check ((Stop-StartedCopy 'P1' $fake 6>$null) -eq $true) 'stopping an exited one is fine'

    # ---- -DryRun reports the preflight ----
    Check ($out -match 'Preflight: FAIL \(would refuse, exit 2\): P1: missing') '-DryRun reports an unusable copy'
    Check ($out -notmatch 'Preflight: PASS') '-DryRun does not pass an empty root'
    foreach ($c in 'P1', 'P2') { New-Copy $c | Out-Null }
    $out2 = & pwsh -NoProfile -File $src -DryRun -Root $tmp 2>&1 | Out-String
    Check ($out2 -match 'Preflight: PASS') '-DryRun passes complete copies'
    $out3 = & pwsh -NoProfile -File $src -DryRun -Root $tmp -Copies 'P1,P1,P9' 2>&1 | Out-String
    Check ($out3 -match 'P1 is listed twice' -and $out3 -match "'P9' is not a test copy name") '-DryRun refuses a doubled or unknown copy'
    Set-Content -LiteralPath (Join-Path $tmp 'registry-dirty.flag') -Value 'x'
    $out4 = & pwsh -NoProfile -File $src -DryRun -Root $tmp 2>&1 | Out-String
    Check ($out4 -match 'snapshot .* is missing or invalid') '-DryRun refuses a dirty session without a usable snapshot'
}
finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }

# ---- -Kill runs before the rest of the script, so every function must be defined above it ----
$killIf = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.IfStatementAst] -and $n.Clauses[0].Item1.Extent.Text -eq '$Kill' }, $true)
$late = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) | Where-Object { $_.Extent.StartOffset -gt $killIf.Extent.StartOffset }
Check ($null -ne $killIf -and @($late).Count -eq 0) 'all functions are defined before the -Kill block'

if ($fail) { Write-Host "$fail FAILED"; exit 1 } else { Write-Host 'ALL OK' }
