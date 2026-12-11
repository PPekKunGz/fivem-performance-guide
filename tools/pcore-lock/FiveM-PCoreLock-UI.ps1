# FiveM P-core Lock - small window to turn the P-core lock on/off for FiveM only.
# Nothing runs when the window is closed. While waiting for the game it checks every 3 s,
# and stops checking as soon as the game is locked.
# Details and how to remove: see docs/GUIDE.md (section 4) in this repository
param([switch]$SelfTest, [string]$SnapshotPath)

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

$PCoreMask = [int64]0xFFFF                                            # i7-14700F: threads 0-15 = P-cores
$AllMask   = [int64]([math]::Pow(2, [Environment]::ProcessorCount) - 1) # every thread
$FiveMExe  = Join-Path $env:LOCALAPPDATA 'FiveM\FiveM.exe'
$LogFile   = Join-Path $PSScriptRoot 'FiveM-PCoreLock.log'

function Write-LockLog($msg) { "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') [UI] $msg" | Out-File $LogFile -Append -Encoding utf8 }
function Get-Game { Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'FiveM_*GTAProcess' } }
function Set-GameMask([int64]$mask) {
    $n = 0
    foreach ($p in Get-Game) { $p.ProcessorAffinity = [IntPtr]$mask; $n++; Write-LockLog ("set {0} pid {1} to 0x{2:X}" -f $p.Name, $p.Id, $mask) }
    return $n
}

# ---------- window ----------
$bg = [Drawing.Color]::FromArgb(24, 26, 31); $card = [Drawing.Color]::FromArgb(34, 37, 44)
$fg = [Drawing.Color]::FromArgb(230, 232, 236); $muted = [Drawing.Color]::FromArgb(150, 155, 165)
$green = [Drawing.Color]::FromArgb(46, 160, 90); $red = [Drawing.Color]::FromArgb(70, 74, 84)
$fontName = 'Leelawadee UI'

$form = New-Object Windows.Forms.Form
$form.Text = 'FiveM P-core Lock'; $form.ClientSize = New-Object Drawing.Size(360, 250)
$form.FormBorderStyle = 'FixedSingle'; $form.MaximizeBox = $false; $form.StartPosition = 'CenterScreen'
$form.BackColor = $bg; $form.ForeColor = $fg; $form.Font = New-Object Drawing.Font($fontName, 10)
if (Test-Path $FiveMExe) { $form.Icon = [Drawing.Icon]::ExtractAssociatedIcon($FiveMExe) }

$title = New-Object Windows.Forms.Label
$title.Text = 'ล็อก FiveM ให้ใช้แค่ P-core'; $title.Font = New-Object Drawing.Font($fontName, 13, [Drawing.FontStyle]::Bold)
$title.Location = New-Object Drawing.Point(20, 16); $title.AutoSize = $true
$form.Controls.Add($title)

$panel = New-Object Windows.Forms.Panel
$panel.BackColor = $card; $panel.Location = New-Object Drawing.Point(20, 52); $panel.Size = New-Object Drawing.Size(320, 72)
$form.Controls.Add($panel)

$gameLbl = New-Object Windows.Forms.Label
$gameLbl.Location = New-Object Drawing.Point(12, 10); $gameLbl.Size = New-Object Drawing.Size(300, 24)
$panel.Controls.Add($gameLbl)

$modeLbl = New-Object Windows.Forms.Label
$modeLbl.Location = New-Object Drawing.Point(12, 38); $modeLbl.Size = New-Object Drawing.Size(300, 24)
$panel.Controls.Add($modeLbl)

$toggle = New-Object Windows.Forms.Button
$toggle.Location = New-Object Drawing.Point(20, 138); $toggle.Size = New-Object Drawing.Size(320, 44)
$toggle.FlatStyle = 'Flat'; $toggle.FlatAppearance.BorderSize = 0; $toggle.ForeColor = [Drawing.Color]::White
$toggle.Font = New-Object Drawing.Font($fontName, 11, [Drawing.FontStyle]::Bold); $toggle.Cursor = 'Hand'
$form.Controls.Add($toggle)

$launch = New-Object Windows.Forms.Button
$launch.Text = 'เปิด FiveM'; $launch.Location = New-Object Drawing.Point(20, 194); $launch.Size = New-Object Drawing.Size(320, 36)
$launch.FlatStyle = 'Flat'; $launch.FlatAppearance.BorderColor = $red; $launch.BackColor = $card; $launch.Cursor = 'Hand'
$form.Controls.Add($launch)

# ---------- state ----------
$script:wantLock = $true     # lock is ON by default when the window opens
$timer = New-Object Windows.Forms.Timer; $timer.Interval = 3000

function Update-View {
    $game = @(Get-Game)
    if ($game.Count -eq 0) {
        $gameLbl.Text = 'เกม: ยังไม่ได้เปิด'; $gameLbl.ForeColor = $muted
        $launch.Enabled = $true
        if ($script:wantLock) { $modeLbl.Text = 'รอเกมเปิด… เจอแล้วจะล็อกให้เอง'; $modeLbl.ForeColor = $muted; $timer.Start() }
        else { $modeLbl.Text = 'ไม่ได้ล็อก'; $modeLbl.ForeColor = $muted; $timer.Stop() }
    } else {
        $g = $game[0]; $mask = [int64]$g.ProcessorAffinity
        $gameLbl.Text = "เกม: เปิดอยู่ ($($g.Name -replace '^FiveM_|_GTAProcess$',''))"; $gameLbl.ForeColor = $fg
        $launch.Enabled = $false
        if ($script:wantLock -and $mask -ne $PCoreMask) { [void](Set-GameMask $PCoreMask); $g.Refresh(); $mask = [int64]$g.ProcessorAffinity }
        if (-not $script:wantLock -and $mask -ne $AllMask) { [void](Set-GameMask $AllMask); $g.Refresh(); $mask = [int64]$g.ProcessorAffinity }
        if ($mask -eq $PCoreMask) { $modeLbl.Text = 'โหมด: P-core เท่านั้น (thread 0–15)'; $modeLbl.ForeColor = [Drawing.Color]::FromArgb(110, 220, 150) }
        elseif ($mask -eq $AllMask) { $modeLbl.Text = "โหมด: ทุกคอร์ ($([Environment]::ProcessorCount) thread)"; $modeLbl.ForeColor = $fg }
        else { $modeLbl.Text = ('โหมด: กำหนดเอง (0x{0:X})' -f $mask); $modeLbl.ForeColor = $fg }
        $timer.Stop()   # game found and set: stop checking
    }
    if ($script:wantLock) { $toggle.Text = 'ล็อก P-core: เปิด  (กดเพื่อปิด)'; $toggle.BackColor = $green }
    else { $toggle.Text = 'ล็อก P-core: ปิด  (กดเพื่อเปิด)'; $toggle.BackColor = $red }
}

$toggle.Add_Click({ $script:wantLock = -not $script:wantLock; Update-View })
$launch.Add_Click({ if (Test-Path $FiveMExe) { Start-Process $FiveMExe; Write-LockLog 'started FiveM' }; Update-View })
$timer.Add_Tick({ Update-View })
$form.Add_Activated({ Update-View })
$form.Add_FormClosed({ $timer.Stop(); $timer.Dispose() })

if ($SelfTest) {
    # headless check used during setup: build the window, run one refresh, print state, exit
    Update-View
    "game=[$($gameLbl.Text)] mode=[$($modeLbl.Text)] toggle=[$($toggle.Text)] timer=$($timer.Enabled)"
    $script:wantLock = $false; Update-View
    "after OFF: mode=[$($modeLbl.Text)]"
    $script:wantLock = $true; Update-View
    "after ON: mode=[$($modeLbl.Text)]"
    if ($SnapshotPath) { $form.StartPosition='Manual'; $form.Location = New-Object Drawing.Point(-3000,-3000); $form.ShowInTaskbar=$false; $form.Opacity=0.01; $form.Show(); [Windows.Forms.Application]::DoEvents(); $form.Opacity=1; [Windows.Forms.Application]::DoEvents(); $bmp = New-Object Drawing.Bitmap($form.Width, $form.Height); $form.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0,0,$form.Width,$form.Height))); $bmp.Save($SnapshotPath); $bmp.Dispose() }
    $form.Dispose(); return
}

Update-View
[void]$form.ShowDialog()
