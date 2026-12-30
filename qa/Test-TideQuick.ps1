param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[switch]$Live)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
[void][Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.Panels.dll'))
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$type=$lib.GetType('TideDock.Views.TideQuick',$true)
$instance=[Reflection.BindingFlags]'Instance,NonPublic'
$static=[Reflection.BindingFlags]'Static,NonPublic'
$enabled=$type.GetField('Enabled',$static)
try{
    $enabled.SetValue($null,$false)
    if($type.GetProperty('Available',$static).GetValue($null)){throw 'Native opt-out ignored'}
}finally{$enabled.SetValue($null,$true)}
function Field([string]$name){$type.GetField($name,$instance).GetValue($card)}
function Call([string]$name,[object[]]$argv=@()){$type.GetMethod($name,$instance).Invoke($card,$argv)}
function Page([string[]]$titles){
    $window.UpdateLayout()
    $grid=Field 'grid'
    if($grid.Count -ne 6){throw 'Incorrect tile count'}
    for($i=0;$i -lt 6;$i++){
        $cell=$grid[$i]
        $b=$cell.Item1
        if([Windows.Automation.AutomationProperties]::GetName($b) -ne $titles[$i]){throw "Wrong tile $i"}
        if($cell.Item3.Effect -or $cell.Item3.ActualHeight -lt 15){throw 'Outlined or clipped label'}
        $expect=if($cell.Item2){48}else{96}
        if([math]::Abs($b.ActualWidth-$expect) -gt 1 -or [math]::Abs($b.ActualHeight-48) -gt 1){throw "Tile size $i"}
    }
}
if(![Windows.Application]::Current){
    $app=[Windows.Application]::new()
    $app.ShutdownMode='OnExplicitShutdown'
}
try{$card=[Activator]::CreateInstance($type,$true)}catch{throw $_.Exception.GetBaseException().ToString()}
$window=Field 'window'
try{
    # Offscreen WPF layout only. Don't enter the user input handlers or send keys.
    $window.Left=-15000;$window.Top=-15000;$window.Width=362;$window.Height=390
    $window.GetType().GetMethod('Prepare',$instance).Invoke($window,@())
    if($window.IsVisible){throw 'Preload should be hidden'}
    $window.ShowActivated=$false;$window.Show();$window.UpdateLayout()
    $first=@('Wi-Fi','蓝牙','飞行模式','辅助功能','实时字幕','夜间模式')
    Page $first
    foreach($name in 'light','volume'){
        $slider=Field $name
        $track=$slider.Template.FindName('PART_Track',$slider)
        if(!$track.Thumb -or $track.ActualWidth -lt 200){throw "Unusable track $name"}
    }
    Call 'Flip' @($true)
    Page @('投放','投影','移动热点','VPN','就近共享','节能模式')
    Call 'Flip' @($false)
    foreach($method in 'Wireless','Bluetooth'){
        Call $method;$window.UpdateLayout()
        if(!(Field 'detail')){throw "Missing $method page"}
        Call 'BackHome';Page $first
    }
    'PASS Wi-Fi and Bluetooth detail pages and return'
    Call 'Accessibility';$window.UpdateLayout()
    if(!(Field 'detail') -or (Field 'home').IsVisible){throw 'Detail page'}
    Call 'BackHome';Page $first
    if((Field 'detail') -or !(Field 'home').IsVisible){throw 'Back'}
    if((Field 'writingVolume') -or (Field 'writingLight')){throw 'Unexpected write'}
    'PASS native opt-out, 12 tiles, detail/back, ink, slider templates'
    if($Live){
        $zone=$lib.GetType('TideDock.Views.DockSystemZone',$true)
        $audio=$zone.GetMethod('QuickAudio',$static).Invoke($null,[object[]]@($null,$null))
        $brightness=$zone.GetMethod('QuickBrightness',$static).Invoke($null,[object[]]@($null))
        $power=$zone.GetMethod('QuickPower',$static).Invoke($null,@())
        $radios=$lib.GetType('TideDock.Views.QuickDevices',$true)
        $flight=$radios.GetMethod('Airplane',$static).Invoke($null,[object[]]@($null))
        if($brightness -notin (-1..100) -or $audio.Item1 -notin (-1..100)){throw 'Invalid system reading'}
        "Read only: speaker=$($audio.Item1) muted=$($audio.Item2) brightness=$brightness power=$($power.Item1) airplane=$flight"
        $frame=[Windows.Threading.DispatcherFrame]::new()
        $stop=[Windows.Threading.DispatcherTimer]::new()
        $stop.Interval=[TimeSpan]::FromMilliseconds(1800)
        $stop.add_Tick({$frame.Continue=$false})
        $stop.Start()
        try{Call 'Start';[Windows.Threading.Dispatcher]::PushFrame($frame)}finally{$stop.Stop()}
        if($audio.Item1 -ge 0 -and !(Field 'volume').IsEnabled){throw 'Missing volume'}
        if($brightness -ge 0 -and !(Field 'light').IsEnabled){throw 'Missing brightness'}
        if((Field 'lightEdit') -ne 0 -or (Field 'volumeEdit') -ne 0){throw 'Sampling triggered a write'}
        "PASS read-back without writes; Wi-Fi=$(Field 'wifi') BT=$(Field 'bt') brightness=$((Field 'light').Value) volume=$((Field 'volume').Value)"
    }
    $firstHandle=[Windows.Interop.WindowInteropHelper]::new($window).Handle
    $window.Hide()
    if((Field 'timer').IsEnabled){throw 'Hidden polling'}
    $window.Show();Page $first
    if([Windows.Interop.WindowInteropHelper]::new($window).Handle -ne $firstHandle){throw 'New window on reopen'}
    'PASS offscreen prelayout, hidden polling stopped, reused HWND'
}finally{$window.Close()}
if((Field 'timer').IsEnabled -or !(Field 'closed')){throw 'Timer leak'}
'PASS closed / timer stopped'
