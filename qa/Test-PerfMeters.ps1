#requires -Version 7.6
# Run in a fresh pwsh -NoProfile -STA process, after a win-x64 publish.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Live)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationFramework
$dir=(Resolve-Path "$AppPath\Island").Path
$asm=[Reflection.Assembly]::LoadFrom("$dir\AI-Island.dll")
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$gpu=$asm.GetType('AI_Island.Services.AdapterMeters',$true)
$meters=$asm.GetType('AI_Island.Services.WindowsMeters',$true)
$disk=$asm.GetType('AI_Island.Services.DriveMeters',$true)
function Check($ok,$msg){if(!$ok){throw $msg}}
$cards=$gpu.GetMethod('Enumerate',$flags).Invoke($null,@())
$cards | ForEach-Object {"DXGI: $($_.Name)"}
$cards.Clear()
$adapter=$gpu.GetNestedType('Adapter',[Reflection.BindingFlags]'NonPublic')
$amd=[Activator]::CreateInstance($adapter,@('AMD fixture',[long]11,[uint32]0x1002,[uint64]8GB,[uint64]16GB))
$intel=[Activator]::CreateInstance($adapter,@('Intel fixture',[long]12,[uint32]0x8086,[uint64]128MB,[uint64]16GB))
$cards.Add($amd);$cards.Add($intel)
$rows=[Collections.Generic.List[ValueTuple[string,double]]]::new()
function Row([string]$name,[double]$value){$rows.Add([ValueTuple[string,double]]::new($name,$value))}
Row "pid_1_$($amd.Key)_eng_1_engtype_3D" 52
Row "pid_2_$($amd.Key)_eng_1_engtype_3D" 36
Row "pid_2_$($amd.Key)_eng_2_engtype_Copy" 15
Row "pid_3_$($intel.Key)_eng_1_engtype_3D" 77
Row "bad" 900
$loads=$gpu.GetMethod('Usage',$flags).Invoke($null,(,$rows))
Check ($loads[$amd.Key] -eq 88 -and $loads[$intel.Key] -eq 77) 'Engine accounting'
$choose=$gpu.GetMethod('Choose',$flags)
Check ($choose.Invoke($null,@($cards,$loads,$null)).Key -eq $amd.Key) 'dGPU selection'
$loads[$intel.Key]=90
Check ($choose.Invoke($null,@($cards,$loads,$amd.Key)).Key -eq $amd.Key) 'Adapter hysteresis'
$loads[$intel.Key]=99
Check ($choose.Invoke($null,@($cards,$loads,$amd.Key)).Key -eq $intel.Key) 'iGPU selection'
$cards.Clear()
Check ($null -eq $choose.Invoke($null,@($cards,$loads,$null))) 'No GPU'
$rows.Clear()
Row 'RAPL_Package0_PP0' 41000
Row '_Total' 80000
$watts=$meters.GetMethod('PackageWatts',$flags)
Check ($null -eq $watts.Invoke($null,(,$rows))) 'No valid CPU rail'
Row 'RAPL_Package0_PKG' 46100
Row 'RAPL_Package1_PKG' 11000
Check ($watts.Invoke($null,(,$rows)) -eq 57.1) 'Energy meter units'
$parse=$disk.GetMethod('ParseHealth',$flags)
$data=[byte[]]::new(560)
$data[8]=3;$data[12]=2;$data[24]=40;$data[29]=2
Check ($null -eq $parse.Invoke($null,(,$data)).Item1) 'Empty health page'
$data[49]=55;$data[50]=1;$data[53]=32;$data[176]=12
$r=$parse.Invoke($null,(,$data))
Check ($r.Item1 -eq 68 -and $r.Item2 -eq 38 -and $r.Item3 -eq 12) 'NVMe units'
$data[24]=80
Check ($null -eq $parse.Invoke($null,(,$data)).Item1) 'Malformed health page'
'Fixture tests passed'
if(!$Live){return}
$svc=[Activator]::CreateInstance($asm.GetType('AI_Island.Services.PerfService',$true))
try {
  $times=@()
  for($j=0;$j -lt 7;$j++){
    if($j){Start-Sleep -Seconds 2}
    $t=[Diagnostics.Stopwatch]::StartNew()
    $s=$svc.Snapshot()
    $t.Stop()
    $times+=$t.Elapsed.TotalMilliseconds
    Check ($s.MemPct -ge 0 -and $s.MemPct -le 100) 'Memory'
    if($j){Check ($s.CpuPct -ge 0 -and $s.CpuPct -le 100) 'CPU'}
    if($null -ne $s.GpuPct){Check ($s.GpuPct -ge 0 -and $s.GpuPct -le 100) 'GPU'}
  }
  $s|Select-Object CpuPct,CpuFreqGhz,CpuPower,SystemZoneTemp,GpuName,GpuPct,GpuMemUsedGb,GpuTemp,GpuPower,SmartLifePct,@{n='SmartDisks';e={$_.SmartDisks.Count}}|Format-List
  'Sample wall ms: '+(($times|ForEach-Object {$_.ToString('F1')}) -join ', ')
} finally {$svc.Dispose()}
Check ($null -eq $svc.Snapshot().MemPct) 'Closed panel must not collect'
'Live test passed'
