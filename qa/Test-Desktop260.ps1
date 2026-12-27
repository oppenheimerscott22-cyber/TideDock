# Run in a fresh pwsh -STA. No changes to Explorer, the dock, or the registry.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Render)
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
# The OS owns the window. Verify one icon impulse, not an animated copy.
$cueType=$a.GetType('TideDock.Native.WindowCue',$true)
$kind=$a.GetType('TideDock.Native.WindowCue+Kind',$true)
$inst=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$begin=$cueType.GetMethod('Begin',$inst)
$sample=$cueType.GetMethod('At',$inst)
function StartCue($name,[long]$ms,[int]$handle=1,[string]$id='app',[bool]$tap=$false){
    $begin.Invoke($cue,@($id,[IntPtr]$handle,[Enum]::Parse($kind,$name),$ms,$tap))
}
function Pose([long]$ms,[string]$id='app'){$sample.Invoke($cue,@($id,$ms))}
function Check($ok,$details){if(!$ok){throw $details}}
Check (!$cueType.GetMethod('DwmRegisterThumbnail',$flags) -and !$cueType.GetField('host',$inst) -and
    !$a.GetType('TideDock.Views.TideBar').GetMethod('RestoreCue',$inst)) 'window clone or late restore still present'
foreach($hz in 60,90,120,144,165,240){
    foreach($mode in 'Restore','Minimize','Launch'){
        $cue=[Activator]::CreateInstance($cueType)
        $duration=@{Restore=280;Minimize=240;Launch=340}[$mode]
        Check (StartCue $mode 1000) 'start'
        $prev=Pose 1000
        $peak=0.;$falling=$false
        for($i=1;$i -le $hz;$i++){
            $time=1000+[math]::Round(1000*$i/$hz)
            $v=Pose $time
            Check ($v.Scale -ge .91 -and $v.Scale -le 1.06 -and $v.Y -gt -4.6 -and $v.Y -lt 2.3) 'unbounded'
            Check ([Math]::Abs($v.Y-$prev.Y) -le 65/$hz) "jump at $hz Hz"
            if([Math]::Abs($v.Y) -lt [Math]::Abs($prev.Y)){$falling=$true}
            if($falling -and [Math]::Abs($v.Y) -gt [Math]::Abs($prev.Y)){throw "second pulse at $hz Hz"}
            $peak=[Math]::Max($peak,[Math]::Abs($v.Y))
            $prev=$v
        }
        $end=Pose (1000+$duration)
        Check ($peak -gt 2 -and $end.Scale -eq 1 -and $end.Y -eq 0) 'endpoint'
        Check (!$cueType.GetMethod('Moving',$inst).Invoke($cue,@([long](1000+$duration)))) 'idle render loop'
    }
}
$cue=[Activator]::CreateInstance($cueType)
Check (StartCue Restore 1000 1 app $true) 'tap'
Check ((Pose 1000).Scale -eq .91) 'button-up discontinuity'
foreach($at in 1000,1005,1040,1130,1400,1580){Check (!(StartCue Restore $at)) "echo at $at"}
Check (!(StartCue Launch 2150 0)) 'catalog restart'
Check ((Pose 1280).Y -eq 0) 'restarted pulse'
$cue=[Activator]::CreateInstance($cueType)
Check (StartCue Minimize 3000) 'minimize'
$before=Pose 3060
Check (StartCue Restore 3060) 'rapid reverse'
Check ($before.Equals((Pose 3060))) 'rapid reversal jumped'
Check (!(StartCue Minimize 3050)) 'late stale event'
Check (StartCue Restore 3080 2 other) 'independent icon'
Check ((Pose 3110).Y -ne (Pose 3110 other).Y) 'wrong app'
Check (StartCue Minimize 3120) 'second reversal swallowed'
$cueType.GetMethod('Clear',$inst).Invoke($cue,@())
Check ((Pose 3140).Y -eq 0 -and (Pose 3140 other).Y -eq 0) 'cancel'
'PASS: system surfaces, 6 frame rates, single impulse, click/event/scan coalescing, reversal, separate apps, cancellation'
if(!$Render){return}
# Exercise the real renderer without acquiring the taskbar lease, showing a
# window, or minimizing/restoring any of the user's apps.
Add-Type -AssemblyName WindowsBase,PresentationCore,System.Windows.Forms,System.Drawing
$null=[Runtime.InteropServices.NativeLibrary]::Load((Get-Item "$AppPath\TideGlass.dll").FullName)
$barType=$a.GetType('TideDock.Views.TideBar',$true)
$deskType=$a.GetType('TideDock.Native.Desk',$true)
$entry=$a.GetType('TideDock.Services.DockApp',$true)
$apps=[Array]::CreateInstance($entry,2)
$icon=[Windows.Interop.Imaging]::CreateBitmapSourceFromHIcon([Drawing.SystemIcons]::Application.Handle,[Windows.Int32Rect]::Empty,[Windows.Media.Imaging.BitmapSizeOptions]::FromEmptyOptions())
foreach($i in 0,1){$apps[$i]=$entry.GetConstructors()[0].Invoke(@("app$i","test$i","T$i",$icon,[IntPtr[]]@((101+$i)),$null))}
$empty=[Collections.Generic.HashSet[string]]::new()
$clock=$cueType.GetProperty('Now',$flags)
$opened=$cueType.GetField('Openings',$flags)
$closed=$cueType.GetField('Closings',$flags)
function Snapshot(){
    $null=$barType.GetMethod('Draw',$inst).Invoke($bar,@([Environment]::TickCount64,$empty,$null,''))
    $width=[int][Math]::Ceiling($barType.GetField('width',$inst).GetValue($bar))
    $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($width,60,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($barType.GetField('paint',$inst).GetValue($bar))
    $bytes=[byte[]]::new($width*60*4)
    $bmp.CopyPixels($bytes,$width*4,0)
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
}
foreach($scale in 1.0,1.5,2.0){
    $desk=$deskType.GetConstructors()[0].Invoke(@([IntPtr]::Zero,0,0,1920,1080,$scale,$true))
    $bar=$barType.GetConstructors()[0].Invoke(@($desk,$null,[Action]{},[Action]{}))
    $show=$barType.GetField('showing',$inst)
    try{
        $bar.Links=$false;$bar.Motion=$true
        $bar.Update($apps,$false)
        $show.SetValue($bar,$true)
        $base=Snapshot
        $o=$opened.GetValue($null);$c=$closed.GetValue($null)
        $change=$barType.GetMethod('WindowChanged',$inst)
        $ms=$clock.GetValue($null)-105
        $change.Invoke($bar,@([IntPtr]101,$true,[long]$ms,$true))
        $change.Invoke($bar,@([IntPtr]101,$true,[long]($ms+40),$false))
        $pose=Snapshot
        if([Windows.SystemParameters]::ClientAreaAnimation -and ![Windows.SystemParameters]::HighContrast){
            Check ($opened.GetValue($null) -eq $o+1 -and $pose -ne $base) 'restore duplicate or no icon feedback'
            $change.Invoke($bar,@([IntPtr]101,$false,$clock.GetValue($null),$true))
            $change.Invoke($bar,@([IntPtr]101,$false,$clock.GetValue($null),$false))
            Check ($closed.GetValue($null) -eq $c+1) 'minimize duplicate'
            Start-Sleep -Milliseconds 300
        }
        Check ((Snapshot) -eq $base) 'stale motion frame'
        $bar.Motion=$false
        $o=$opened.GetValue($null)
        $change.Invoke($bar,@([IntPtr]102,$true,$clock.GetValue($null),$true))
        Check ($opened.GetValue($null) -eq $o -and (Snapshot) -eq $base) 'motion disabled'
        "PASS: hidden TideBar / $scale scale, click plus OS echo, pixel-perfect return, motion off"
    }finally{$show.SetValue($bar,$false);$bar.Dispose()}
}
