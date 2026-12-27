# Run in a fresh pwsh -STA. No changes to Explorer, the dock, or the registry.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework
$a=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$pair=$a.GetType('TideDock.Native.DesktopGesture').GetMethod('Pair',$flags)
if(!$pair.Invoke($null,@([long]1,0,0)) -or $pair.Invoke($null,@([long]10000,0,0)) -or
   $pair.Invoke($null,@([long]10,4000,1)) -or $pair.Invoke($null,@([long]-1,0,0))){throw 'desktop pair'}
$s=$a.GetType('TideDock.Native.ShellAdapter')
$category=$s.GetMethod('Category',$flags)
$profile=$s.GetMethod('Profile',$flags)
foreach($case in @(
 @('explorer','CabinetWClass','Explorer',1),
 @('SearchHost','Windows.UI.Core.CoreWindow','Start',2),
 @('ShellHost','ControlCenterWindow','Notifications',4),
 @('SystemSettings','WinUIDesktopWin32WindowClass','Settings',8),
 @('WINWORD','OpusApp','',0),@('wps','CabinetWClass','',0),@('explorer','#32770','',0)
)){
 $key=$category.Invoke($null,@($case[0],$case[1]))
 if($key -cne $case[2]){throw "category $key"}
 foreach($dark in $true,$false){
  $v=$profile.Invoke($null,@($key,$dark))
  if($v.Flag -ne $case[3]){throw "profile $key"}
 }
}
$pop=$a.GetType('TideDock.Native.WindowCue').GetMethod('Pop',$flags)
$box=[Windows.Rect]::new(-1320,30,1200,730)
foreach($hz in 60,120,144,165,240){
 foreach($open in $false,$true){
  $last=$null;$peak=0
  foreach($frame in 0..$hz){
   $time=$frame/[double]$hz
   $r=$pop.Invoke($null,@($box,-700.0,900.0,$time,$open))
   if([Math]::Abs($r.Width/$r.Height-1200/730) -gt .00001 -or $r.Width -gt 1219.21 -or $r.Width -lt 45.99){throw "size $frame"}
   if($last -and [Math]::Abs($r.Width-$last.Width) -gt 2600/$hz){throw 'jump'}
   $peak=[math]::max($peak,$r.Width)
   if(($frame -eq 0 -and !$open) -or ($frame -eq $hz -and $open)){if(!$r.Equals($box)){throw 'endpoint'}}
   $last=$r
  }
  if($open -and $peak -le 1200){throw 'no settle'}
 }
}
'PASS desktop timing, shell selection, proportional pop at 60/120/144/165/240 Hz'
