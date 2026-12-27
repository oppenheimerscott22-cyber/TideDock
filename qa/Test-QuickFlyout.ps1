param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Live)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
$panels=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.Panels.dll'))
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$bounds=$lib.GetType('TideDock.Native.ShellAdapter',$true).GetMethod('QuickBounds',$flags)
$desk=$lib.GetType('TideDock.Native.Desk',$true)
$passed=0
foreach($monitor in @(@(0,0,3840,2160),@(-1440,-108,1440,2452),@(1920,-900,3200,-180))){
    $left,$top,$right,$bottom=$monitor
    foreach($dpi in 1.0,1.25,1.5,1.75,2.0){
        $display=[Activator]::CreateInstance($desk,@([IntPtr]::Zero,$left,$top,$right,$bottom,$dpi,$false))
        $bar=$bottom-[int](64*$dpi)
        $w=[int](384*$dpi)
        foreach($h in @([int](460*$dpi),($bottom-$top))){
            foreach($x in @($left,[int](($left+$right)/2),($right-1))){
                $box=$bounds.Invoke($null,@($display,$x,$bar,$w,$h))
                if($box.X -lt ($left+[int](16*$dpi)) -or ($box.X+$box.Width) -gt ($right-[int](16*$dpi)) -or
                   ($box.Y+$box.Height) -ne ($bar-[int](10*$dpi)) -or $box.Width -ne $w -or $box.Height -ne $h){
                    throw "Quick settings edge/size: $box"
                }
                if($x -eq ($left+$right)/2 -and [math]::Abs($x-$box.X-$w/2) -gt .5){throw "Center: $box"}
                $passed++
            }
        }
        $last=21*$dpi
        foreach($ms in 0..245){
            $offset=[TideDock.Panels.PanelEntrance]::Offset($dpi,$ms)
            if($offset -gt $last -or $offset -lt 0 -or ($ms -ge 210 -and $offset -ne 0)){throw "Offset: $dpi $ms $offset"}
            $last=$offset
        }
    }
}
if([TideDock.Panels.PanelEntrance]::Enabled($false)){throw 'Motion opt-out ignored'}
"PASS $passed native card positions, mixed DPI and tall hosts; entrance curve and opt-out"
$footer=$lib.GetType('TideDock.Native.ShellAdapter',$true).GetMethod('NearGear',$flags)
foreach($width in 384,480,576,768){
    $hostRect=[Activator]::CreateInstance($lib.GetType('TideDock.Native.Win32+RECT',$true))
    $hostRect.Right=-120;$hostRect.Left=-120-$width;$hostRect.Bottom=1700
    $pt=[Activator]::CreateInstance($lib.GetType('TideDock.Native.Win32+POINT',$true))
    foreach($case in @(@(0.11,0.095,1),@(0.7,0.10,0),@(0.50,0.35,0),@(0.1,-0.04,0),@(0,0,0))){
        $pt.X=$hostRect.Right-[int]($case[0]*$width)
        $pt.Y=$hostRect.Bottom-[int]($case[1]*$width)
        if($footer.Invoke($null,@($hostRect,$pt)) -ne [bool]$case[2]){throw "Wrong card footer geometry: $width $case"}
    }
}
'PASS gear footer vs battery, sliders and dock outside the native card'
$route=$lib.GetType('TideDock.Views.TideBar').GetMethod('PanelFor',$flags)
foreach($case in @(@(0,'','',1),@(3,'explorer','',0),@(-2,'','Clock',2),@(-2,'','Battery',-1),@(4,'editor','',-1))){
    if($route.Invoke($null,@($case[0],$case[1],$case[2])) -ne $case[3]){throw "Menu toggle route: $case"}
}
'PASS dock Start, files and calendar routes vs native and unrelated actions'
if(!$Live){return}
# Exercise cached panels outside the desktop. Do not send Win+A in automated builds.
function Pump([int]$ms){
    $frame=[Windows.Threading.DispatcherFrame]::new()
    $timer=[Windows.Threading.DispatcherTimer]::new()
    $timer.Interval=[TimeSpan]::FromMilliseconds($ms)
    $timer.add_Tick({$frame.Continue=$false})
    $timer.Start()
    try{[Windows.Threading.Dispatcher]::PushFrame($frame)}finally{$timer.Stop()}
}
$t=$panels.GetType('TideDock.Panels.DesktopPanel',$true)
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$active=$t.GetField('entering',$flags)
$offsetField=$t.GetField('enterOffset',$flags)
$old=[Threading.SynchronizationContext]::Current
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new())
try{
    foreach($n in 0..2){
        $p=[Activator]::CreateInstance($t,@($n,[Action]{},[Action[int]]{}))
        try{
            $stage=$t.GetField('stage',$flags).GetValue($p)
            foreach($mode in @('off','interrupt','reopen','repeat')){
                $p.MotionEnabled=$mode -ne 'off'
                $p.Present(-12800,-12000,1920,900,1.0,$null,$null,$null,$true)
                $expected=[TideDock.Panels.PanelEntrance]::Enabled($p.MotionEnabled)
                if($p.IsActive -or $active.GetValue($p) -ne $expected -or (($stage.Opacity -lt 1) -ne $expected)){
                    throw "Panel $n initial state $mode"
                }
                if($mode -ne 'interrupt'){
                    if($mode -eq 'repeat'){$p.Present(-12800,-12000,1920,900,1.0,$null,$null,$null,$true)}
                    elseif($expected){Pump 410}
                    if($active.GetValue($p) -or $offsetField.GetValue($p) -ne 0 -or $stage.Opacity -ne 1){throw "Panel $n did not settle: $mode"}
                }
                $p.Hide()
                if($active.GetValue($p) -or $stage.Opacity -ne 1){throw "Panel $n did not cancel"}
            }
            "PASS panel $n entrance, interrupt, hidden reopen, repeated present and passive focus"
            $p.MotionEnabled=$true
            $p.Present(-12800,-12000,1920,900,1.0,$null,$null,$null,$true)
            Pump 350
            $p.Dismiss()
            if([TideDock.Panels.PanelEntrance]::Enabled($true)){
                if(!$p.IsDismissing){throw "No exit $n"}
                # Drive one mid-flight frame directly. A background-priority
                # dispatcher timer can be starved by continuous composition.
                Start-Sleep -Milliseconds 105
                $t.GetMethod('WatchPointer',$flags).Invoke($p,@())
                if(!$p.IsVisible -or !$p.IsDismissing -or $stage.Opacity -ge 1 -or $offsetField.GetValue($p) -le 0){
                    throw "No reverse movement $n visible=$($p.IsVisible) closing=$($p.IsDismissing) opacity=$($stage.Opacity) dy=$($offsetField.GetValue($p))"
                }
                $before=$stage.Opacity
                $y=$offsetField.GetValue($p)
                $p.Present(-12800,-12000,1920,900,1.0,$null,$null,$null,$true)
                if($p.IsDismissing -or $stage.Opacity -ne $before -or $offsetField.GetValue($p) -ne $y){throw "Reversal snapped $n"}
                Pump 310
                if(!$p.IsVisible -or $stage.Opacity -ne 1 -or $offsetField.GetValue($p) -ne 0){throw "Reopen failed $n"}
                $p.Dismiss();$p.Dismiss()
                Pump 330
            }
            if($p.IsVisible -or $active.GetValue($p) -or $stage.Opacity -ne 1){throw "Exit didn't finish $n"}
            $p.MotionEnabled=$false
            $p.Present(-12800,-12000,1920,900,1.0,$null,$null,$null,$true)
            $p.Dismiss()
            if($p.IsVisible -or $active.GetValue($p)){throw "Disabled exit animated $n"}
            "PASS panel $n reverse, interrupted close, duplicate dismiss and motion opt-out"
        }finally{$p.Close()}
    }
}finally{[Threading.SynchronizationContext]::SetSynchronizationContext($old)}
