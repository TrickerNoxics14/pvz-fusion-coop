<#
.SYNOPSIS
  Start test copies of the game, or (-Kill) stop them and restore the registry.
  All copies share one registry key that Unity writes on quit. The first launch of a session exports that key
  to launch-registry-snapshot.reg and sets registry-dirty.flag; while the flag exists later launches reuse the
  snapshot (never re-export a possibly polluted key). -Kill restores from that snapshot only when the flag is
  set and no game process is running, and clears the flag and pids.json only after the restore succeeded.
  A copy is started only when it is complete (mod and testcopy.json present) and so cannot run against the owner's
  save; it must then report its save isolation as applied, or it is stopped again.
  -Kill stops the processes recorded in pids.json and any game running out of <Root>\P1..P4.
  -RegKey / -Root / -ProcessName exist so the logic can be tested against a scratch key and folder.
#>
[CmdletBinding()]
param(
    [string[]]$Copies = @('P1', 'P2'),
    [switch]$Kill,
    [string]$Root = $(if ($env:FUSIONMP_TEST_ROOT) { $env:FUSIONMP_TEST_ROOT } else { 'C:\Games\PvZF_MP' }),
    [string]$RegKey = 'HKCU\Software\LanPiaoPiao\PlantsVsZombiesRH',
    [string]$ProcessName = 'PlantsVsZombiesRH',
    # Refuse to start a copy when free commit (Win32_OperatingSystem.FreeVirtualMemory) is below this many GB.
    [double]$MinFreeGB = 13,
    # Before the 2nd and later copies, when free commit is the only failing gate: seconds to wait for it to recover.
    [int]$SettleSeconds = 90,
    # Start even though other (non-game) processes hold more than 1 GB of working set. ON by default (owner, 2026-12-06); -AllowOthers:$false makes such a process refuse the launch (exit 2).
    [switch]$AllowOthers,
    # Seconds to wait for each copy's bot pipe to answer `status` before launching the next copy.
    [int]$PipeWaitSeconds = 180,
    # Run both gates (free commit, other big programs) and the copy checks, say what would happen, and launch nothing (no registry snapshot either).
    [switch]$DryRun,
    # The owner's real save folder. Copied to <Root>\owner-save-backups\launch-<time> before every launch (newest 10 kept).
    [string]$OwnerSaveDir = (Join-Path $env:USERPROFILE 'AppData\LocalLow\LanPiaoPiao\PlantsVsZombiesRH')
)
$ErrorActionPreference = 'Stop'
# Owner's order 2026-12-06: this gate is waived by default. Pass -AllowOthers:$false to bring it back. The free-commit gate and the foreign-game gate stay.
if (-not $PSBoundParameters.ContainsKey('AllowOthers')) { $AllowOthers = [switch]$true }
$PidFile  = Join-Path $Root 'pids.json'
$SnapFile = Join-Path $Root 'launch-registry-snapshot.reg'
$DirtyFlag = Join-Path $Root 'registry-dirty.flag'
$RegFull  = $RegKey -replace '^HKCU\\','HKEY_CURRENT_USER\'

# The recorded entries. A damaged file (crash mid-write) must not stop -Kill: it is kept aside and the readable entries are used.
function Read-Pids {
    if (-not (Test-Path -LiteralPath $PidFile)) { return @() }
    $raw = Get-Content -LiteralPath $PidFile -Raw
    if ([string]::IsNullOrWhiteSpace($raw)) { return @() }
    $damaged = $false
    try { $items = @($raw | ConvertFrom-Json) } catch { $items = @(); $damaged = $true }
    $good = @($items | Where-Object { $_ -and ($_.pid -as [int]) -gt 0 -and ($_.start -as [long]) -gt 0 })
    if ($damaged -or $good.Count -ne $items.Count) {
        $aside = "$PidFile.damaged-" + (Get-Date -Format 'yyyyMMdd-HHmmss')
        Copy-Item -LiteralPath $PidFile -Destination $aside -Force
        Write-Host "WARNING: $PidFile is damaged; kept a copy as $aside and used the $($good.Count) readable entries"
    }
    return $good
}
function Write-Pids($list) {
    ConvertTo-Json -InputObject @($list) | Set-Content -LiteralPath $PidFile -Encoding UTF8
}
# A tracked entry is alive only if the same pid still has the recorded start time (guards pid reuse).
function Get-TrackedProcess($entry) {
    $p = Get-Process -Id $entry.pid -ErrorAction SilentlyContinue
    if (-not $p) { return $null }
    # A pid reused by a process this user cannot inspect has no StartTime: that is not our process, not an error.
    try { if ($p.StartTime.ToFileTimeUtc() -eq [long]$entry.start) { return $p } } catch {}
    return $null
}
function Get-GameProcesses { @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue) }

# Pure: game processes running out of a test copy folder (<root>\P1..P4), recorded in pids.json or not.
# Nothing else under the root, and nothing with an unreadable path, counts.
function Get-CopyProcesses($procs, [string]$gameName, [string]$root) {
    $base = [System.IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
    @($procs | Where-Object { $_ -and $_.ProcessName -eq $gameName -and $_.Path } | Where-Object {
        $full = [System.IO.Path]::GetFullPath($_.Path)
        $full.StartsWith($base, [System.StringComparison]::OrdinalIgnoreCase) -and $full.Substring($base.Length) -match '^P[1-4]\\'
    })
}

# Why a copy must not be started (nothing = safe). Without the mod and its testcopy.json a copy is a normal game
# that reads and writes the owner's real save.
function Get-CopyProblems([string]$root, [string]$copy, $gameProcs, [string]$gameName) {
    if ($copy -cnotmatch '^P[1-4]\z') { return "'$copy' is not a test copy name (P1..P4)" }
    $dir = Join-Path $root $copy
    foreach ($rel in 'PlantsVsZombiesRH.exe', 'version.dll', 'Mods\FusionMP.dll', 'UserData\FusionMP\testcopy.json') {
        if (-not (Test-Path -LiteralPath (Join-Path $dir $rel) -PathType Leaf)) { "${copy}: missing $rel in $dir (make-test-copies.ps1, then deploy.ps1)" }
    }
    $cfg = Join-Path $dir 'UserData\FusionMP\testcopy.json'
    if (Test-Path -LiteralPath $cfg -PathType Leaf) {
        try { $id = (Get-Content -LiteralPath $cfg -Raw | ConvertFrom-Json).id } catch { $id = $null }
        if ($id -cne $copy) { "${copy}: testcopy.json has id '$id', expected '$copy'" }
    }
    foreach ($g in (Get-CopyProcesses $gameProcs $gameName $root)) {
        if ([System.IO.Path]::GetFullPath($g.Path).StartsWith([System.IO.Path]::GetFullPath($dir).TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
            "${copy} is already running (pid $($g.Id))"
        }
    }
}

# A registry snapshot -Kill can restore from: present, not empty, and holding the key.
function Test-Snapshot([string]$path, [string]$regFull) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return $false }
    if ((Get-Item -LiteralPath $path).Length -eq 0) { return $false }
    return [bool](Select-String -LiteralPath $path -SimpleMatch "[$regFull]" -Quiet)
}

# Stops a copy this run just started, through its own process object so nothing else can be hit. True when it is gone.
function Stop-StartedCopy([string]$copy, $proc) {
    try {
        if (-not $proc.HasExited) { $proc.Kill(); Write-Host "$copy stopped (pid=$($proc.Id))" }
        return [bool]$proc.WaitForExit(30000)
    } catch {
        Write-Host "$copy could NOT be stopped (pid=$($proc.Id)): $($_.Exception.Message)"
        return $false
    }
}

# Pure: processes other than the game whose working set is above $limit bytes, biggest first.
# Windows system processes are excluded (-notin is case-insensitive); they are not user programs.
function Get-BigOthers($procs, [string]$gameName, [long]$limit) {
    $systemProcs = @('Memory Compression', 'System', 'Registry', 'Idle', 'vmmem', 'vmmemWSL', 'MsMpEng', 'dwm', 'explorer')
    @($procs | Where-Object { $_ } | Where-Object { $_.ProcessName -ne $gameName -and $_.ProcessName -notin $systemProcs -and $_.WorkingSet64 -gt $limit } | Sort-Object WorkingSet64 -Descending)
}

# Pure: game processes that are NOT test copies under $root (the owner's own game). An unreadable path counts as foreign.
function Get-ForeignGames($procs, [string]$gameName, [string]$root) {
    $prefix = [System.IO.Path]::GetFullPath($root).TrimEnd('\') + '\'
    @($procs | Where-Object { $_ } | Where-Object {
        $_.ProcessName -eq $gameName -and
        -not ($_.Path -and [System.IO.Path]::GetFullPath($_.Path).StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase))
    })
}

# Pure: both gates, plus any copy or state problems found by the caller. Returns Ok, the refusal reasons (empty when
# Ok), the free commit reading, and CommitOnly: too little free commit is the one and only reason.
function Get-GateResult([double]$freeGB, [double]$minFreeGB, $bigOthers, [bool]$allowOthers, $foreignGames, $problems) {
    $reasons = @()
    $foreignGames = @($foreignGames | Where-Object { $_ })
    if ($foreignGames.Count -gt 0) {   # never waived by -AllowOthers
        $own = ($foreignGames | ForEach-Object { "pid {0} ({1})" -f $_.Id, $(if ($_.Path) { $_.Path } else { 'path unreadable' }) }) -join ', '
        $reasons += "the game is running outside the test root: $own. Ask the owner to close their own game; do not stop it"
    }
    if ($freeGB -lt $minFreeGB) { $reasons += ("not enough free commit: {0} GB free, need >= {1} GB" -f $freeGB, $minFreeGB) }
    $bigOthers = @($bigOthers | Where-Object { $_ })   # @($null) would be one element
    if ($bigOthers.Count -gt 0 -and -not $allowOthers) {
        $names = ($bigOthers | ForEach-Object { "{0} (pid {1}, {2} MB)" -f $_.ProcessName, $_.Id, [int]($_.WorkingSet64 / 1MB) }) -join ', '
        $reasons += "other programs use more than 1 GB: $names. Close them or pass -AllowOthers"
    }
    $reasons += @($problems | Where-Object { $_ })
    [pscustomobject]@{ Ok = ($reasons.Count -eq 0); Reasons = $reasons; FreeGB = $freeGB; CommitOnly = ($freeGB -lt $minFreeGB -and $reasons.Count -eq 1) }
}

# The gate before a further copy. A copy still loading holds much more commit than it keeps, so when this run has
# started a copy and free commit is the ONLY failing gate, check again every 5 s for up to $seconds. $check runs
# every gate afresh (its argument: $true = print nothing); $now and $sleep are the clock, replaced by the test.
function Wait-Gate([scriptblock]$check, [int]$started, [int]$seconds,
    [scriptblock]$now = { Get-Date }, [scriptblock]$sleep = { param($s) Start-Sleep -Seconds $s }) {
    $g = & $check $false
    if ($started -lt 1 -or $seconds -le 0 -or -not $g.CommitOnly) { return $g }
    Write-Host "Waiting up to $seconds s for memory to settle: $($g.Reasons[0])"
    $from = & $now
    do {
        & $sleep 5
        $g = & $check $true
        $waited = ((& $now) - $from).TotalSeconds
    } while ($g.CommitOnly -and $waited -lt $seconds)
    Write-Host ("Waited {0:n0} s; final reading: {1} GB free commit" -f $waited, $g.FreeGB)
    return $g
}

function Show-Resources($problems, [switch]$Quiet) {
    # Prints the memory numbers and big processes (unless -Quiet), runs both gates, returns the gate result.
    $os = Get-CimInstance Win32_OperatingSystem
    $freeGB  = [math]::Round($os.FreeVirtualMemory / 1MB, 2)      # FreeVirtualMemory is in KB
    $totalGB = [math]::Round($os.TotalVirtualMemorySize / 1MB, 2)
    $usedGB  = [math]::Round($totalGB - $freeGB, 2)
    $heavy = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.WorkingSet64 -gt 1GB } | Sort-Object WorkingSet64 -Descending)
    if (-not $Quiet) {
        Write-Host ("Commit: total {0} GB, used {1} GB, free {2} GB (need >= {3} GB before each copy)" -f $totalGB, $usedGB, $freeGB, $MinFreeGB)
        if ($heavy.Count -gt 0) {
            Write-Host 'Processes using more than 1 GB of working set:'
            foreach ($h in $heavy) { Write-Host ("  {0,-34} pid={1,-7} {2,6} MB" -f $h.ProcessName, $h.Id, [int]($h.WorkingSet64 / 1MB)) }
        } else { Write-Host 'No process uses more than 1 GB of working set.' }
    }
    $others = Get-BigOthers $heavy $ProcessName 1GB
    $foreign = Get-ForeignGames @(Get-Process -Name $ProcessName -ErrorAction SilentlyContinue) $ProcessName $Root
    return (Get-GateResult $freeGB $MinFreeGB $others ([bool]$AllowOthers) $foreign $problems)
}

# FUSIONMP_OFFSCREEN=1: test copies stay out of sight (owner 2026-12-05). Their windows are moved off every screen
# without taking focus; they still draw, so the bot's screenshots work.
function Move-Offscreen($proc) {
    if (-not ('TestWin' -as [type])) {
        Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class TestWin {
    delegate bool Each(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(Each f, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int t, uint flags);
    public static int Away(int pid) {
        int n = 0;
        EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p);
            if (p == pid && IsWindowVisible(h)) { SetWindowPos(h, IntPtr.Zero, -6000, 100, 0, 0, 0x0001 | 0x0004 | 0x0010); n++; }
            return true; }, IntPtr.Zero);
        return n;
    }
}
'@
    }
    [void][TestWin]::Away($proc.Id)
}

# Waits until the copy answers `status` with its save isolation applied. Throws when it exits, never answers,
# or answers that it is not isolated.
function Wait-BotPipe([string]$copy, $proc, [int]$seconds) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) {
        if ($env:FUSIONMP_OFFSCREEN) { Move-Offscreen $proc }
        if ($proc.HasExited) { throw "$copy exited (code $($proc.ExitCode)) before its bot pipe answered" }
        $unsafe = $null
        $c = New-Object System.IO.Pipes.NamedPipeClientStream('.', "FusionMP-$copy", [System.IO.Pipes.PipeDirection]::InOut)
        try {
            $c.Connect(1000)
            $w = New-Object System.IO.StreamWriter($c); $w.AutoFlush = $true
            $w.WriteLine('{"id":1,"cmd":"status","args":{}}')
            $r = New-Object System.IO.StreamReader($c)
            # Bounded read: a server that accepts but never answers must not hang the script past its deadline.
            $remainMs = [int][math]::Max(500, ($end - (Get-Date)).TotalMilliseconds)
            $task = $r.ReadLineAsync()
            $line = if ($task.Wait([math]::Min($remainMs, 5000))) { $task.Result } else { $null }
            if ($line) {
                $reply = $line | ConvertFrom-Json
                if ($reply.ok -eq $true) {
                    $iso = $reply.data.isolation
                    if ($iso.applied -eq $true -and [int]$iso.alarms -eq 0) { if ($env:FUSIONMP_OFFSCREEN) { Move-Offscreen $proc }; return }
                    $unsafe = "$copy answered, but its save is NOT isolated (applied=$($iso.applied), owner-folder alarms=$($iso.alarms), dataPath=$($iso.dataPath))"
                }
            }
        } catch {} finally { $c.Dispose() }
        if ($unsafe) { throw $unsafe }
        Start-Sleep -Seconds 1
    }
    throw "$copy bot pipe did not answer status within $seconds s"
}

New-Item -ItemType Directory -Force -Path $Root | Out-Null

if ($Kill) {
    $procs = @(Read-Pids | ForEach-Object { Get-TrackedProcess $_ } | Where-Object { $_ })
    # Also games started from a test copy folder that pids.json does not know (launch interrupted, file lost).
    $known = @($procs | ForEach-Object { $_.Id })
    $procs += @(Get-CopyProcesses (Get-GameProcesses) $ProcessName $Root | Where-Object { $known -notcontains $_.Id })
    foreach ($p in $procs) { Write-Host "stopping pid=$($p.Id)"; Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    foreach ($p in $procs) { try { $p.WaitForExit(30000) | Out-Null } catch {} }

    if (-not (Test-Path -LiteralPath $DirtyFlag)) { Write-Host 'nothing to restore'; exit 0 }

    $running = Get-GameProcesses
    if ($running.Count -gt 0) {
        $outside = @(Get-ForeignGames $running $ProcessName $Root | ForEach-Object { $_.Id })
        $list = ($running | ForEach-Object { "pid=$($_.Id)" + $(if ($outside -contains $_.Id) { ' (outside the test root: the owner''s own game)' } else { ' (test copy)' }) }) -join ', '
        Write-Host "Not restoring: $ProcessName still running: $list. Ask the owner to close their own game; do not stop it. Then run -Kill again (flag kept)."
        exit 1
    }
    if (-not (Test-Path -LiteralPath $SnapFile)) { Write-Host "Launch snapshot missing: $SnapFile (flag kept)"; exit 1 }

    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'owner-save.ps1') -RestoreRegistry -SnapshotFile $SnapFile -RegKey $RegKey -StateDir $Root
    if ($LASTEXITCODE -ne 0) { Write-Host "registry restore failed (exit $LASTEXITCODE); pids.json and flag kept"; exit 1 }

    Write-Pids @()
    Remove-Item -LiteralPath $DirtyFlag -Force
    $used = Join-Path $Root ('launch-registry-snapshot.used-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.reg')
    Move-Item -LiteralPath $SnapFile -Destination $used -Force
    Write-Host "restored; snapshot kept as $used"
    exit 0
}

$copyList = @($Copies | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$gate = Show-Resources

# Checks made before anything is touched (the registry included).
$problems = @()
$games = Get-GameProcesses
$seen = @{}
foreach ($c in $copyList) {
    if ($seen[$c]) { $problems += "$c is listed twice"; continue }
    $seen[$c] = $true
    $problems += @(Get-CopyProblems $Root $c $games $ProcessName)
}
if ((Test-Path -LiteralPath $DirtyFlag) -and -not (Test-Snapshot $SnapFile $RegFull)) {
    $problems += "registry-dirty.flag is set but the snapshot $SnapFile is missing or invalid, so -Kill could not restore the registry; sort that out first"
}

if ($DryRun) {
    Write-Host ("DryRun: would launch {0} one at a time, waiting up to {1} s for each bot pipe. Both gates are checked before every copy; after the first, a shortage of free commit alone is waited out for up to {2} s." -f ($copyList -join ', '), $PipeWaitSeconds, $SettleSeconds)
    if ($gate.Ok) { Write-Host 'Gates: PASS' } else { foreach ($r in $gate.Reasons) { Write-Host "Gates: FAIL (would refuse, exit 2): $r" } }
    if ($problems.Count -eq 0) { Write-Host 'Preflight: PASS' } else { foreach ($r in $problems) { Write-Host "Preflight: FAIL (would refuse, exit 2): $r" } }
    exit 0
}
if (-not $gate.Ok) { foreach ($r in $gate.Reasons) { Write-Host "Refusing to launch: $r" }; exit 2 }
if ($problems.Count -gt 0) { foreach ($r in $problems) { Write-Host "Refusing to launch: $r" }; exit 2 }

# A copy of the owner's real save before any game starts; no copy, no launch.
if (Test-Path -LiteralPath $OwnerSaveDir) {
    $bakRoot = Join-Path $Root 'owner-save-backups'
    $bak = Join-Path $bakRoot ('launch-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Path $bak -Force | Out-Null
    Copy-Item -Path (Join-Path $OwnerSaveDir '*') -Destination $bak -Recurse -Force
    $want = @(Get-ChildItem -LiteralPath $OwnerSaveDir -Recurse -File -Force).Count
    $got  = @(Get-ChildItem -LiteralPath $bak -Recurse -File -Force).Count
    if ($got -lt $want) { throw "owner save backup incomplete ($got of $want files in $bak); not launching" }
    Write-Host "Owner save backup: $bak ($got files)"
    Get-ChildItem -LiteralPath $bakRoot -Directory -Filter 'launch-*' | Sort-Object Name -Descending | Select-Object -Skip 10 |
        ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force }
} else {
    Write-Host "Owner save folder not present ($OwnerSaveDir); nothing to back up"
}

if (-not (Test-Path -LiteralPath $DirtyFlag)) {
    & reg.exe export $RegFull $SnapFile /y 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "reg export failed (exit $LASTEXITCODE); not launching" }
    if (-not (Test-Snapshot $SnapFile $RegFull)) { throw "launch snapshot invalid; not launching" }
    Set-Content -LiteralPath $DirtyFlag -Value (Get-Date -Format 'o')
    Write-Host "Registry snapshot: $SnapFile (dirty flag set)"
} else {
    Write-Host "Registry already dirty; reusing existing snapshot $SnapFile"
}

$entries = @(Read-Pids | Where-Object { Get-TrackedProcess $_ })
$started = 0   # copies started by this run
foreach ($c in $copyList) {
    if ($started -gt 0) {
        $g = Wait-Gate {
            param($quiet)
            $more = @(Get-CopyProblems $Root $c (Get-GameProcesses) $ProcessName)
            # A -Kill run meanwhile removes these; a copy started after that could not be undone.
            if (-not ((Test-Path -LiteralPath $DirtyFlag) -and (Test-Snapshot $SnapFile $RegFull))) {
                $more += "registry-dirty.flag or the snapshot $SnapFile is gone or invalid"
            }
            Show-Resources $more -Quiet:$quiet
        } $started $SettleSeconds
        if (-not $g.Ok) { foreach ($r in $g.Reasons) { Write-Host "Refusing to launch ${c}: $r" }; Write-Host 'Already launched copies are left running.'; exit 2 }
    }
    $dir = Join-Path $Root $c
    $exe = Join-Path $dir 'PlantsVsZombiesRH.exe'
    # Again right before the start: the copy may have been rebuilt since the preflight.
    $bad = @(Get-CopyProblems $Root $c (Get-GameProcesses) $ProcessName)
    if ($bad.Count -gt 0) { foreach ($r in $bad) { Write-Host "Refusing to launch ${c}: $r" }; Write-Host 'Already launched copies are left running.'; exit 2 }
    $playerLog = Join-Path $dir 'player.log'
    for ($attempt = 1; ; $attempt++) {
        $gameArgs = @('-screen-fullscreen', '0', '-screen-width', '960', '-screen-height', '540', '-logFile', $playerLog)
        if ($env:FUSIONMP_OFFSCREEN) { $gameArgs += '--melonloader.hideconsole' }
        $p = Start-Process -FilePath $exe -WorkingDirectory $dir -PassThru -ArgumentList $gameArgs
        try {
            $entries += [pscustomobject]@{ copy = $c; pid = $p.Id; start = $p.StartTime.ToFileTimeUtc() }
            Write-Pids $entries
            Write-Host "$c pid=$($p.Id); waiting for its bot pipe (max $PipeWaitSeconds s)"
            Wait-BotPipe $c $p $PipeWaitSeconds
            break
        } catch {
            $msg = $_.Exception.Message
            # Seen twice in the 3a runs: the process stalls inside MelonLoader's bootstrap ("Preferences Loaded!" is
            # its last line) and Unity never starts, so player.log stays empty. That stall only, once per copy: retried.
            $stalledBeforeUnity = ($msg -like '*did not answer status*') -and (-not (Test-Path -LiteralPath $playerLog) -or (Get-Item -LiteralPath $playerLog).Length -eq 0)
            # 2026-12-04: it also stalls later, with Unity up, while the mods are still loading (about 4 s in, at varying
            # points; cause unknown). Same rule: the mod never reported itself loaded, so the copy is started once more.
            $melonLog = Join-Path $dir 'MelonLoader\Latest.log'
            if (-not $stalledBeforeUnity -and ($msg -like '*did not answer status*') -and -not (Select-String -LiteralPath $melonLog -Pattern 'FusionMP \S+ loaded \(build' -Quiet -ErrorAction SilentlyContinue)) { $stalledBeforeUnity = $true }
            Write-Host "$c FAILED: $msg"
            if (Stop-StartedCopy $c $p) { $entries = @($entries | Where-Object { $_.pid -ne $p.Id }); Write-Pids $entries }
            if ($stalledBeforeUnity -and $attempt -eq 1 -and -not $p.HasExited) { Write-Host "$c RETRY: still running but stalled while starting; could not be stopped"; exit 1 }
            if ($stalledBeforeUnity -and $attempt -eq 1) { Write-Host "$c RETRY: it stalled while starting (before the mod loaded); starting it once more"; continue }
            # A copy that cannot be tracked, never answers or is not isolated must not stay up for someone to click into.
            Write-Host 'Copies launched before it are left running. Run launch.ps1 -Kill to stop them and restore the registry.'
            exit 1
        }
    }
    Write-Host "$c bot pipe answered, save isolation applied"
    $started++
}
