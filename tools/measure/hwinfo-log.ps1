# Reads HWiNFO Shared Memory (HWiNFO > Sensors > Settings > Main Settings > 'Shared Memory Support', Sensors window must stay open).
# Usage:  .\hwinfo-log.ps1 -List                                  list CPU/GPU/board sensors
#         .\hwinfo-log.ps1 -Seconds 900 -Out hw-log.csv            log ~every 0.9 s for 15 minutes
# Sensor labels (e.g. 'MOS', 'CPU Package Power') match an i7-14700F + MSI board; adjust the patterns for other hardware.
param([int]$Seconds = 0, [string]$Out = '', [switch]$List)
Add-Type -AssemblyName System.Core
function Open-SM { [IO.MemoryMappedFiles.MemoryMappedFile]::OpenExisting('Global\HWiNFO_SENS_SM2', [IO.MemoryMappedFiles.MemoryMappedFileRights]::Read) }
function Read-Str($b, $off, $len) { $e = [Array]::IndexOf($b, [byte]0, $off, $len); if ($e -lt 0) { $e = $off + $len }; [Text.Encoding]::GetEncoding(1252).GetString($b, $off, $e - $off) }
function Get-Snapshot {
  $mm = Open-SM; $v = $mm.CreateViewAccessor(0, 0, [IO.MemoryMappedFiles.MemoryMappedFileAccess]::Read)
  try {
    $sig = $v.ReadUInt32(0); if ($sig -ne 0x53695748 -and $sig -ne 0x48576953) { throw "bad signature 0x{0:X}" -f $sig }
    $secOff = $v.ReadUInt32(20); $secSz = $v.ReadUInt32(24); $secN = $v.ReadUInt32(28)
    $rdOff  = $v.ReadUInt32(32); $rdSz  = $v.ReadUInt32(36); $rdN  = $v.ReadUInt32(40)
    $buf = New-Object byte[] ($rdOff + $rdSz * $rdN); [void]$v.ReadArray(0, $buf, 0, $buf.Length)
    $sens = for ($i=0; $i -lt $secN; $i++) { $o = $secOff + $i*$secSz; Read-Str $buf ($o+8+128) 128 | % { if ($_ ) { $_ } else { Read-Str $buf ($o+8) 128 } } }
    # sensor name: use original name (offset 8), user name (offset 136)
    $sens = for ($i=0; $i -lt $secN; $i++) { $o = $secOff + $i*$secSz; $n = Read-Str $buf ($o+136) 128; if (-not $n) { $n = Read-Str $buf ($o+8) 128 }; $n }
    for ($i=0; $i -lt $rdN; $i++) { $o = $rdOff + $i*$rdSz
      [pscustomobject]@{ Type=[BitConverter]::ToUInt32($buf,$o); Sensor=$sens[[BitConverter]::ToUInt32($buf,$o+4)]
        Label=(Read-Str $buf ($o+12+128) 128 | % { if ($_) { $_ } else { Read-Str $buf ($o+12) 128 } }); Unit=(Read-Str $buf ($o+12+256) 16)
        Value=[BitConverter]::ToDouble($buf,$o+12+256+16) } }
  } finally { $v.Dispose(); $mm.Dispose() }
}
if ($List) { Get-Snapshot | ? { $_.Unit -in '°C','W','MHz','%' -and $_.Sensor -match 'CPU|DTS|Package|Core|MS-7D99|GPU|Enhanced' } | ft Sensor,Label,Unit,@{n='Value';e={[math]::Round($_.Value,1)}} -auto | Out-String -Width 250; return }
if ($Seconds -gt 0) {
  $rows = @(); $end = (Get-Date).AddSeconds($Seconds)
  while ((Get-Date) -lt $end) {
    $s = Get-Snapshot
    $temps = $s | ? { $_.Unit -eq '°C' }
    function V($pat, $unit) { ($s | ? { $_.Label -match $pat -and $_.Unit -eq $unit } | select -First 1).Value }
    $pc = $s | ? { $_.Label -match '^P-core \d+ T0 Clock|^P-core \d+ Clock' -and $_.Unit -eq 'MHz' }
    $rows += [pscustomobject]@{
      t = (Get-Date).ToString('HH:mm:ss')
      cpuPkgC = V '^CPU Package$' '°C'; cpuMaxCoreC = V '^Max CPU/Thread Temperature|^Core Max$' '°C'
      cpuPkgW = V '^CPU Package Power$' 'W'; cpuIA_W = V '^IA Cores Power$' 'W'
      pClkMax = ($pc | measure Value -Maximum).Maximum; effClkMax = (($s | ? { $_.Label -match 'Core \d+ T0 Effective Clock|Core \d+ Effective Clock' -and $_.Unit -eq 'MHz' }) | measure Value -Maximum).Maximum
      pCoreMaxC = ($s | ? { $_.Label -match '^P-core \d+$' -and $_.Unit -eq '°C' } | measure Value -Maximum).Maximum; plLimit1 = V '^PL1 Power Limit' 'W'
      vrmC = V '^VRM|^MOS' '°C'; mbC = V '^Motherboard|^System' '°C'; gpuC = V '^GPU Temperature$' '°C'
      throttleThermal = V 'Thermal Throttling \(HOT\)$|Core Thermal Throttling' 'Yes/No'; powerLimit = V 'Power Limit Exceeded|Package/Ring Power Limit' 'Yes/No'
    }
    Start-Sleep -Milliseconds 800
  }
  $rows | Export-Csv $Out; "samples: $($rows.Count)"
}

