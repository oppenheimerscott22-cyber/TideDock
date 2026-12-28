#requires -Version 7.6
# pwsh -NoProfile -STA -File .\qa\Test-DeskFeedback.ps1 [-ExpectWired]
# Read-only network status; synthetic glass in a non-activating offscreen
# window smaller than the capture minimum. No external window is switched.
param([string]$AppPath=(Join-Path $PSScriptRoot '..\app'),[string]$IslandDll,[switch]$ExpectWired)
$ErrorActionPreference='Stop'
if(!$IslandDll){$IslandDll=Join-Path $AppPath 'Island\AI-Island.dll'}
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework
foreach($file in 'WinRT.Runtime.dll','Microsoft.Windows.SDK.NET.dll','TideDock.Panels.dll'){
    [void][Reflection.Assembly]::LoadFrom((Join-Path $AppPath $file))
}
$lib=[Reflection.Assembly]::LoadFrom((Join-Path $AppPath 'TideDock.dll'))
$island=[Reflection.Assembly]::LoadFrom($IslandDll)
$stat=[Reflection.BindingFlags]'Static,NonPublic,Public'
$inst=[Reflection.BindingFlags]'Instance,NonPublic,Public'
$zone=$lib.GetType('TideDock.Views.DockSystemZone',$true)
$zone.GetMethod('ReadStatus',$stat).Invoke($null,@())
$state=$zone.GetField('sample',$stat).GetValue($null)
$label=$zone.GetProperty('WiredStatus',$stat).GetValue($null)
$wired=$state.NetworkIcon -eq [string][char]0xe839
if(($ExpectWired -and !$wired) -or ($wired -and $label -notlike '有线网络*') -or
   (!$wired -and $label) -or ($wired -and $label -ne $state.NetworkName)){throw "Link mismatch: $label"}
"PASS dock network: $($state.NetworkName); quick footer: '$label'"

$app=[Windows.Application]::new()
$app.ShutdownMode='OnExplicitShutdown'
$type=$lib.GetType('TideDock.Views.TideQuick',$true)
$quick=[Activator]::CreateInstance($type,$true)
try{
    $footer=$type.GetField('linkStatus',$inst).GetValue($quick)
    if($footer.Text -ne $label){throw 'Stale quick status'}
    $footer.Measure([Windows.Size]::new(156,40))
    if($footer.DesiredSize.Width -ge 156){throw 'Wired label may be clipped'}
    $wifi=$type.GetField('grid',$inst).GetValue($quick)[0].Item1
    if([Windows.Automation.AutomationProperties]::GetName($wifi) -ne 'Wi-Fi'){throw 'Wi-Fi switch replaced'}
    'PASS quick status separate from Wi-Fi'
}finally{$type.GetField('window',$inst).GetValue($quick).Close()}

$glassType=$island.GetType('AI_Island.Views.PopupGlass',$true)
$paceType=$island.GetType('AI_Island.Views.GlassCadence',$true)
$pressure=$paceType.GetProperty('UnderPressure',$stat)
$win=[Windows.Window]::new()
try{
    $win.Content=[Windows.Controls.Border]::new()
    $win.Content.Child=[Windows.Controls.Grid]::new()
    $glassType.GetMethod('Attach',$stat).Invoke($null,@($win,$win.Content))
    $glass=$win.Resources[$glassType]
    function Field($name){$glassType.GetField($name,$inst).GetValue($glass)}
    $timer=Field 'timer'
    $probe=$paceType.GetField('probe',$inst).GetValue($timer)
    function Following {$paceType.GetProperty('Following',$inst).GetValue($timer)}
    function WaitUI($ms){
        $frame=[Windows.Threading.DispatcherFrame]::new()
        $delay=[Windows.Threading.DispatcherTimer]::new()
        $delay.Interval=[TimeSpan]::FromMilliseconds($ms)
        $delay.add_Tick({$delay.Stop();$frame.Continue=$false})
        try{$delay.Start();[Windows.Threading.Dispatcher]::PushFrame($frame)}finally{$delay.Stop()}
    }
    $take=$paceType.GetMethod('TakeFrame',$stat)
    foreach($rate in 60,90,120,144,165,240,300){
        $argsFrame=[object[]]@([long]0,[long][math]::Round(1e7/$rate),[long]0)
        $count=0
        for($f=0;$f -lt 2*$rate;$f++){
            $argsFrame[0]=[long][math]::Round(1e7*$f/(2*$rate))
            if($take.Invoke($null,$argsFrame)){$count++}
        }
        if($count -ne $rate){throw "Display gate: $count for $rate Hz"}
    }
    'PASS synthetic 60/90/120/144/165/240/300 Hz on a faster compositor'
    $win.Width=$win.Height=2
    $win.WindowStyle='None';$win.ResizeMode='NoResize'
    $win.WindowStartupLocation='Manual';$win.Left=$win.Top=-15000
    $win.ShowActivated=$false;$win.IsHitTestVisible=$false;$win.ShowInTaskbar=$false
    $win.Show()
    $hz=$paceType.GetProperty('DisplayHz',$inst).GetValue($timer)
    if(!$timer.IsEnabled -or !(Following) -or $hz -lt 2){throw "Window's display: $hz"}
    "PASS monitor: $hz Hz"
    $paint=$glassType.GetMethod('Paint',$inst)
    $bytes=$glassType.GetField('sample',$inst).GetValue($glass)
    $paint.Invoke($glass,(,$bytes))
    $bitmap=Field 'bitmap'
    if(!$bitmap -or !(Following)){throw 'First active frame'}
    WaitUI 850
    $paint.Invoke($glass,(,$bytes))
    if((Following) -or $probe.Interval.TotalMilliseconds -ne 64){throw 'Static frame reset active timer'}
    $pressure.SetValue($null,$true)
    WaitUI 200
    if($probe.Interval.TotalMilliseconds -ne 128){throw 'Idle pressure guard'}
    [Array]::Fill[byte]($bytes,255)
    $paint.Invoke($glass,(,$bytes))
    if(!(Following) -or ![object]::ReferenceEquals($bitmap,(Field 'bitmap')) -or
       $win.Foreground.Color.ToString() -ne '#FF0A0D15'){throw 'Fast repaint, reuse or contrast'}
    $win.Hide()
    if($timer.IsEnabled -or (Following)){throw 'Hidden frame subscription'}
    $win.Show()
    if(!$timer.IsEnabled -or !(Following)){throw 'Reopen did not resume'}
    $paceType.GetMethod('BackOff',$inst).Invoke($timer,@())
    if((Following) -or $probe.Interval.TotalMilliseconds -ne 1000){throw 'Failed capture backoff'}
    'PASS compositor -> static 64ms -> pressure idle 128ms -> compositor; reuse, contrast, hide/reopen, backoff'
}finally{$pressure.SetValue($null,$false);$win.Close()}
