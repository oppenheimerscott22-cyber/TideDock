#requires -Version 7.6
# Read-only. The optional live check reads the audio session state and tests the
# player mapping. It does not send transport commands, log titles, or record sound.
param([string]$Dll=(Join-Path $PSScriptRoot '..\app\Island\AI-Island.dll'),[switch]$Live)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$lib=[Reflection.Assembly]::LoadFrom((Get-Item -LiteralPath $Dll).FullName)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$activity=$lib.GetType('AI_Island.Services.PlayerActivity',$true)
$words=$lib.GetType('AI_Island.Services.PlayerWords',$true)
$clock=$lib.GetType('AI_Island.Views.LyricConductor',$true)
$step=$clock.GetField('LiveInterval',$flags).GetRawConstantValue()
# Check both the existing low-latency lyric sampling target and the separate
# standby clock. Neither is the refresh rate of the animated card itself.
$idle=$clock.GetField('IdleInterval',$flags).GetRawConstantValue()
if($step -ne 30 -or $idle -ne 1350){throw "unexpected lyric cadence: active=$step idle=$idle"}
$map=$words.GetMethod('Player',$flags)
foreach($name in 'cloudmusic','QQMusic','KuGou','KwMusic'){
    if($map.Invoke($null,@("$name.exe")) -cne $name){throw "mapping: $name"}
}
if($map.Invoke($null,@('ordinary music folder'))){throw 'unknown application matched'}
"PASS: player mapping, capture target $step ms"
if(!$Live){return}
$probe=$activity.GetMethod('Probe',$flags)
try{
    $pidHint=[uint32]0
    foreach($i in 1..4){
        $item=$probe.Invoke($null,@($pidHint))
        if(!$item){throw 'No active supported player during live check'}
        if($i -eq 1){$pidHint=$item.Pid}
        if(!$item.Playing -or $item.Pid -ne $pidHint){throw 'player stopped or changed'}
        if(!$item.Title){throw 'Missing title fallback'}
        if($i -lt 4){Start-Sleep -Milliseconds 180}
    }
    "PASS: $($item.App) playing 4/4, targeted window=$([bool]$item.Main)"
}finally{$activity.GetMethod('Clear',$flags).Invoke($null,$null)}
