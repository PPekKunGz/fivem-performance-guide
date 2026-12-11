# FiveM P-core lock (one-shot)
# Limits the FiveM game process to the P-cores of the i7-14700F
# (logical processors 0-15 = mask 0xFFFF), then exits. Nothing keeps running afterwards.
#
#   No switch : lock the game if it is running; if it isn't yet, wait for it
#               (check every 3 s, give up after 10 min), lock it, exit.
#   -Launch   : start FiveM first, then do the same.
#
# Details and how to remove: see docs/GUIDE.md (section 4) in this repository
param([switch]$Launch)

$PCoreMask = [IntPtr]0xFFFF
$log = Join-Path $PSScriptRoot 'FiveM-PCoreLock.log'
function Write-LockLog($msg) {
    $line = "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') $msg"
    Write-Host $line
    $line | Out-File $log -Append -Encoding utf8
}

if ($Launch) {
    Start-Process "$env:LOCALAPPDATA\FiveM\FiveM.exe"
    Write-LockLog 'started FiveM'
}

$deadline = (Get-Date).AddMinutes(10)
do {
    $game = Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'FiveM_*GTAProcess' }
    if ($game) { break }
    Start-Sleep -Seconds 3
} while ((Get-Date) -lt $deadline)

if (-not $game) {
    Write-LockLog 'FiveM game not found within 10 minutes, nothing locked'
    exit 1
}

foreach ($p in $game) {
    $p.ProcessorAffinity = $PCoreMask
    $p.Refresh()
    Write-LockLog ("locked {0} pid {1} to P-cores (affinity 0x{2:X})" -f $p.Name, $p.Id, [int64]$p.ProcessorAffinity)
}
